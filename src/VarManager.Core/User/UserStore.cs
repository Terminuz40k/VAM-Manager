using System.Globalization;
using System.Text.Json;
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

    /// <summary>Free tags, each once (case-insensitive), in the order they were added.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>The user accepts what the look bundles, so it gets no "Can be de-bloated" badge (D14-8).</summary>
    public bool BundleAccepted { get; set; }

    /// <summary>Left out of the Looks list until hidden looks are shown (R1-15). Changes no files.</summary>
    public bool Hidden { get; set; }

    /// <summary>A free-text note for every version (D16-2); null for none. Left out of the file when null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    /// <summary>
    /// Notes for one version only (D16-2), keyed by the version number as text ("3"). A version's own
    /// note shows instead of <see cref="Note"/>. Null (and left out of the file) when there are none.
    /// A key that isn't a version number (a hand edit) is kept as it is but never shown.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? VersionNotes { get; set; }

    /// <summary>
    /// The package type the user chose for Sort into folders (D16-1), as a type id from
    /// PackageTypes.json ("Hair"); null (and left out of the file) lets the type rule decide. An id
    /// this version doesn't know (written by a newer one) is kept but not used.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SortType { get; set; }

    /// <summary>
    /// Fields written by a newer version of the app, kept as they are so loading and saving here
    /// doesn't drop them (forward compatibility).
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonIgnore]
    public bool IsEmpty => Look == LookOverride.None && !Favorite && Rating == 0 && Tags.Count == 0 && !BundleAccepted && !Hidden
        && Note is null && VersionNotes is not { Count: > 0 } && SortType is null && Extra is not { Count: > 0 };
}

/// <summary>A tag and how many packages carry it.</summary>
public sealed record TagCount(string Tag, int Count);

/// <summary>A named collection of packages (Creator.Package ids). It can be empty.</summary>
public sealed class CollectionData
{
    public string Name { get; set; } = "";

    public List<string> Packages { get; set; } = [];
}

/// <summary>A collection and how many packages are in it.</summary>
public sealed record CollectionCount(string Name, int Count);

/// <summary>
/// Where a disabled package was installed and which archive file was verified identical to it
/// before it was deleted (D8-1), so Enable puts that file back in the same subfolder.
/// </summary>
public sealed class DisabledPackage
{
    /// <summary>The subfolder of AddonPackages it was in; empty for the top.</summary>
    public string Folder { get; set; } = "";

    /// <summary>The archive file that backed the delete.</summary>
    public string ArchiveCopy { get; set; } = "";

    public DateTimeOffset DisabledAt { get; set; }
}

/// <summary>One dependency stripped from a package: its name and the exact block removed from meta.json.</summary>
public sealed class StrippedDependency
{
    public string Name { get; set; } = "";

    /// <summary>The JSON removed from meta.json's dependencies, nested dependencies included.</summary>
    public string Json { get; set; } = "";
}

/// <summary>
/// One strip of one package version (D11-3): what was removed and when, and the SHA-256 of the
/// original (kept in the archive) and of the stripped file. Restoring marks it, it is never deleted.
/// </summary>
public sealed class StripRecord
{
    /// <summary>Creator.Package.Version of the stripped file.</summary>
    public string FullName { get; set; } = "";

    public DateTimeOffset StrippedAt { get; set; }

    public List<StrippedDependency> Dependencies { get; set; } = [];

    /// <summary>
    /// The plugin code and program files removed by Strip flagged code (U1-5), as entry paths. Null
    /// (and left out of user.json) for a strip that removed only dependencies, as every strip before U1-5.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? CodeFiles { get; set; }

    /// <summary>
    /// The value Var Manager set in meta.json's "customOptions" › "preloadMorphs" ("true" or "false",
    /// D18-3). Null (and left out of user.json) when the change didn't touch it. With no dependencies
    /// and no code files, the record is a preload change only.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PreloadMorphs { get; set; }

    public string OriginalSha256 { get; set; } = "";

    public string? StrippedSha256 { get; set; }

    /// <summary>The archive file holding the original.</summary>
    public string ArchiveCopy { get; set; } = "";

    /// <summary>When the original was put back, or the package disabled; null while the strip is in place.</summary>
    public DateTimeOffset? RestoredAt { get; set; }

    /// <summary>The strip ended because the package was disabled, not restored: enabling it again offers the same strip.</summary>
    public bool EndedByDisable { get; set; }

    public bool IsActive => RestoredAt is null;

    /// <summary>Fields written by a newer version of the app, kept as they are so loading and saving here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>The health check's own data in user.json (D18-5).</summary>
public sealed class HealthCheckData
{
    /// <summary>When the last run finished; null before the first.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? LastRun { get; set; }

    /// <summary>Problems marked "ignore", by their key ("type|subject"), in the order they were marked.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Ignored { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// Reads <c>healthCheck</c> leniently (D18-5): a value of the wrong type is dropped (the whole object, or
/// just a bad <c>lastRun</c> or a non-text ignore key) instead of making user.json unreadable.
/// </summary>
internal sealed class LenientHealthCheckConverter : JsonConverter<HealthCheckData>
{
    public override HealthCheckData? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return null;
        var data = new HealthCheckData();
        foreach (var property in root.EnumerateObject())
        {
            if (property.NameEquals("lastRun"))
            {
                if (property.Value.ValueKind == JsonValueKind.String && property.Value.TryGetDateTimeOffset(out var when))
                    data.LastRun = when;
            }
            else if (property.NameEquals("ignored"))
            {
                if (property.Value.ValueKind == JsonValueKind.Array)
                {
                    var keys = property.Value.EnumerateArray().Where(k => k.ValueKind == JsonValueKind.String).Select(k => k.GetString()!).ToList();
                    data.Ignored = keys.Count == 0 ? null : keys;
                }
            }
            else
            {
                (data.Extra ??= [])[property.Name] = property.Value.Clone();
            }
        }
        return data;
    }

    public override void Write(Utf8JsonWriter writer, HealthCheckData value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        if (value.LastRun is { } when)
            writer.WriteString("lastRun", when);
        if (value.Ignored is { Count: > 0 } ignored)
        {
            writer.WritePropertyName("ignored");
            writer.WriteStartArray();
            foreach (var key in ignored)
                writer.WriteStringValue(key);
            writer.WriteEndArray();
        }
        foreach (var (name, element) in value.Extra ?? [])
        {
            writer.WritePropertyName(name);
            element.WriteTo(writer);
        }
        writer.WriteEndObject();
    }
}

/// <summary>Contents of user.json: the user's own data, keyed by Creator.Package so it survives updates.</summary>
public sealed class UserFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public Dictionary<string, PackageUserData> Packages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named collections; a package can be in several.</summary>
    public List<CollectionData> Collections { get; set; } = [];

    /// <summary>Disabled packages by full name (Creator.Package.Version).</summary>
    public Dictionary<string, DisabledPackage> Disabled { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The strip log (D11-3) by Creator.Package, oldest first.</summary>
    public Dictionary<string, List<StripRecord>> Strips { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Favorite texture sets (T8-1), by their key (<c>TextureSetKey</c>): version-independent, so a
    /// favorite survives rescans and package updates. Null, and left out of the file, when there are none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TextureSetFavorites { get; set; }

    /// <summary>
    /// Where a generated look's specular, gloss and bump settings come from when the body is taken
    /// from a texture set (T6-3, SPEC 7.3), by the set's key (<c>TextureSetKey</c>): <c>"set"</c> for
    /// the set's own. A set not listed keeps the look's (the default), so only <c>"set"</c> is stored.
    /// A value this version doesn't know (written by a newer one) is kept but not used. Null, and left
    /// out of the file, when there are none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? TextureSetMaterials { get; set; }

    /// <summary>
    /// The colour of nipples and genitals in a body swap with a texture set's body (T5-6), by the set's key
    /// (<c>TextureSetKey</c>): the tone match's <c>featureColour</c> value. A set not listed uses the default,
    /// <c>"natural"</c>. Null, and left out of the file, when there are none; older versions keep it as an
    /// unknown field, and a value this version doesn't know is kept but not used.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? TextureSetFeatureColours { get; set; }

    /// <summary>
    /// The genitals donor chosen for a look (T11-8b), by the look's texture set key (<c>TextureSetKey</c>),
    /// as a donor key (<c>GenitalDonorKeys</c>). A look not listed uses the default donor in settings.
    /// Null, and left out of the file, when there are none; older versions keep it as an unknown field.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? GenitalDonors { get; set; }

    /// <summary>
    /// The library health check (D18-5): when it last ran and the problems marked "ignore". Null, and
    /// left out of the file, until the check first runs; older versions keep it as an unknown field.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(LenientHealthCheckConverter))]
    public HealthCheckData? HealthCheck { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are (forward compatibility).</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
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

    /// <summary>Parts of user.json that were kept but can't be used (a version note under a key that isn't a version number).</summary>
    public IReadOnlyList<string> LoadWarnings { get; private set; } = [];

    public DataFileLoadResult<UserFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new UserFile(), UserFile.CurrentSchemaVersion);
        lock (_gate)
        {
            // Deserializing replaces the dictionary, and with it the case-insensitive comparer.
            var packages = new Dictionary<string, PackageUserData>(StringComparer.OrdinalIgnoreCase);
            var warnings = new List<string>();
            foreach (var (id, data) in result.Value.Packages ?? [])
            {
                if (data is null)
                    continue;
                data.Tags = (data.Tags ?? []).Select(Normalize).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                data.Note = NormalizeNote(data.Note);
                data.VersionNotes = TidyVersionNotes(id, data.VersionNotes, warnings);
                data.SortType = string.IsNullOrWhiteSpace(data.SortType) ? null : data.SortType.Trim();
                packages[id] = data;
            }
            result.Value.Packages = packages;
            // Tidy names, and merge collections whose names differ only in case.
            result.Value.Collections = (result.Value.Collections ?? [])
                .Where(c => c is not null && Normalize(c.Name).Length > 0)
                .GroupBy(c => Normalize(c.Name), StringComparer.OrdinalIgnoreCase)
                .Select(g => new CollectionData
                {
                    Name = Normalize(g.First().Name),
                    Packages = g.SelectMany(c => c.Packages ?? []).Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
                })
                .ToList();
            result.Value.Disabled = new Dictionary<string, DisabledPackage>(
                (result.Value.Disabled ?? []).Where(d => d.Value is not null), StringComparer.OrdinalIgnoreCase);
            // Same package id in different case: one list, oldest first.
            result.Value.Strips = (result.Value.Strips ?? [])
                .Where(s => s.Value is not null)
                .GroupBy(s => s.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    g => g.Key,
                    g => g.SelectMany(s => s.Value).Where(r => r is not null).OrderBy(r => r.StrippedAt).ToList(),
                    StringComparer.OrdinalIgnoreCase);
            // Texture set favorites: each key once (case-insensitive), blanks dropped.
            var favorites = (result.Value.TextureSetFavorites ?? [])
                .Where(k => !string.IsNullOrWhiteSpace(k))
                .Select(k => k.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            result.Value.TextureSetFavorites = favorites.Count == 0 ? null : favorites;
            // Material choices per set: case-insensitive keys, blanks dropped.
            var materials = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in result.Value.TextureSetMaterials ?? [])
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    materials[key.Trim()] = value.Trim();
            }
            result.Value.TextureSetMaterials = materials.Count == 0 ? null : materials;
            // Feature colour choices per set: the same tidying.
            var colours = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in result.Value.TextureSetFeatureColours ?? [])
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    colours[key.Trim()] = value.Trim();
            }
            result.Value.TextureSetFeatureColours = colours.Count == 0 ? null : colours;
            // Genitals donor per look: the same tidying.
            var donors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in result.Value.GenitalDonors ?? [])
            {
                if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(value))
                    donors[key.Trim()] = value.Trim();
            }
            result.Value.GenitalDonors = donors.Count == 0 ? null : donors;
            // Health check ignores: each key once (case-insensitive), blanks dropped.
            if (result.Value.HealthCheck is { } health)
            {
                var ignored = (health.Ignored ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                health.Ignored = ignored.Count == 0 ? null : ignored;
            }
            _file = result.Value;
            LoadResult = result;
            LoadWarnings = warnings;
            foreach (var warning in warnings)
                System.Diagnostics.Trace.WriteLine("user.json: " + warning);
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

    /// <summary>After texture set favorites changed and were saved, with the keys that changed (T8-1).</summary>
    public event EventHandler<IReadOnlyCollection<string>>? TextureSetFavoritesChanged;

    /// <summary>Whether the texture set with this key (<c>TextureSetKey</c>) is a favorite (T8-1).</summary>
    public bool IsTextureSetFavorite(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return false;
        lock (_gate)
            return _file.TextureSetFavorites?.Contains(key.Trim(), StringComparer.OrdinalIgnoreCase) == true;
    }

    /// <summary>Every favorite texture set key, in the order they were marked.</summary>
    public IReadOnlyList<string> TextureSetFavorites()
    {
        lock (_gate)
            return _file.TextureSetFavorites?.ToList() ?? [];
    }

    /// <summary>Marks or unmarks texture sets as favorites and saves user.json (T8-1).</summary>
    public void SetTextureSetFavorite(IEnumerable<string> keys, bool favorite)
    {
        var changed = new List<string>();
        try
        {
            lock (_gate)
            {
                var list = _file.TextureSetFavorites ?? [];
                foreach (var raw in keys)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    var key = raw.Trim();
                    var at = list.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                    if (favorite && at < 0)
                    {
                        list.Add(key);
                        changed.Add(key);
                    }
                    else if (!favorite && at >= 0)
                    {
                        list.RemoveAt(at);
                        changed.Add(key);
                    }
                }
                if (changed.Count == 0)
                    return;
                _file.TextureSetFavorites = list.Count == 0 ? null : list;
                DataFile.Save(FilePath, _file);
            }
        }
        finally
        {
            if (changed.Count > 0)
                TextureSetFavoritesChanged?.Invoke(this, changed);
        }
    }

    /// <summary>
    /// The material choice for a texture set (T6-3): <c>"set"</c> when the generated look takes the
    /// set's specular, gloss and bump settings; null for the default, the look's own.
    /// </summary>
    public string? TextureSetMaterial(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;
        lock (_gate)
            return _file.TextureSetMaterials?.GetValueOrDefault(key.Trim());
    }

    /// <summary>
    /// Remembers a texture set's material choice and saves user.json (T6-3). Null, empty or
    /// <c>"character"</c> (the default) forgets it.
    /// </summary>
    public void SetTextureSetMaterial(string key, string? choice)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        var k = key.Trim();
        var value = string.IsNullOrWhiteSpace(choice) || choice.Trim().Equals(DefaultTextureSetMaterial, StringComparison.OrdinalIgnoreCase) ? null : choice.Trim();
        lock (_gate)
        {
            var map = _file.TextureSetMaterials ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var old = map.GetValueOrDefault(k);
            if (string.Equals(old, value, StringComparison.Ordinal))
                return;
            if (value is null)
                map.Remove(k);
            else
                map[k] = value;
            _file.TextureSetMaterials = map.Count == 0 ? null : map;
            DataFile.Save(FilePath, _file);
        }
    }

    /// <summary>
    /// The genitals donor chosen for a look (T11-8b), by the look's texture set key; null when the look
    /// uses the default donor (settings).
    /// </summary>
    public string? GenitalDonor(string? lookKey)
    {
        if (string.IsNullOrWhiteSpace(lookKey))
            return null;
        lock (_gate)
            return _file.GenitalDonors?.GetValueOrDefault(lookKey.Trim());
    }

    /// <summary>Remembers a look's genitals donor and saves user.json (T11-8b). Null or blank forgets it (the default donor again).</summary>
    public void SetGenitalDonor(string lookKey, string? donorKey)
    {
        if (string.IsNullOrWhiteSpace(lookKey))
            return;
        var k = lookKey.Trim();
        var value = string.IsNullOrWhiteSpace(donorKey) ? null : donorKey.Trim();
        lock (_gate)
        {
            var map = _file.GenitalDonors ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.Equals(map.GetValueOrDefault(k), value, StringComparison.Ordinal))
                return;
            if (value is null)
                map.Remove(k);
            else
                map[k] = value;
            _file.GenitalDonors = map.Count == 0 ? null : map;
            DataFile.Save(FilePath, _file);
        }
    }

    /// <summary>The default colour of nipples and genitals in a body swap (T5-6), not stored.</summary>
    public const string DefaultTextureSetFeatureColour = "natural";

    /// <summary>The colour chosen for a texture set's nipples and genitals in a body swap (T5-6); null for the default.</summary>
    public string? TextureSetFeatureColour(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return null;
        lock (_gate)
            return _file.TextureSetFeatureColours?.GetValueOrDefault(key.Trim());
    }

    /// <summary>Remembers that choice and saves user.json (T5-6). Null, empty or the default forgets it.</summary>
    public void SetTextureSetFeatureColour(string key, string? choice)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;
        var k = key.Trim();
        var value = string.IsNullOrWhiteSpace(choice) || choice.Trim().Equals(DefaultTextureSetFeatureColour, StringComparison.OrdinalIgnoreCase) ? null : choice.Trim();
        lock (_gate)
        {
            var map = _file.TextureSetFeatureColours ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.Equals(map.GetValueOrDefault(k), value, StringComparison.Ordinal))
                return;
            if (value is null)
                map.Remove(k);
            else
                map[k] = value;
            _file.TextureSetFeatureColours = map.Count == 0 ? null : map;
            DataFile.Save(FilePath, _file);
        }
    }

    /// <summary>The default material choice, not stored: the look's own settings.</summary>
    public const string DefaultTextureSetMaterial = "character";

    /// <summary>Raised after the health check's ignore list changed and was saved (D18-5).</summary>
    public event EventHandler? HealthIgnoredChanged;

    /// <summary>Keys of the health check problems marked "ignore" (D18-5), case-insensitive.</summary>
    public IReadOnlySet<string> HealthIgnored()
    {
        lock (_gate)
            return new HashSet<string>(_file.HealthCheck?.Ignored ?? [], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>When the health check last ran (D18-5); null before the first run.</summary>
    public DateTimeOffset? HealthLastRun()
    {
        lock (_gate)
            return _file.HealthCheck?.LastRun;
    }

    /// <summary>Marks health check problems as ignored, or shows them again, and saves user.json (D18-5).</summary>
    public void SetHealthIgnored(IEnumerable<string> keys, bool ignored) =>
        ChangeHealthIgnored(ignored ? keys : [], ignored ? [] : keys);

    /// <summary>Adds and removes ignored health check problems in one save of user.json (D18-5).</summary>
    public void ChangeHealthIgnored(IEnumerable<string> add, IEnumerable<string> remove)
    {
        var changed = false;
        try
        {
            lock (_gate)
            {
                var health = _file.HealthCheck ?? new HealthCheckData();
                var list = health.Ignored ?? [];
                foreach (var (raw, ignored) in remove.Select(k => (k, false)).Concat(add.Select(k => (k, true))))
                {
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    var key = raw.Trim();
                    var at = list.FindIndex(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase));
                    if (ignored && at < 0)
                    {
                        list.Add(key);
                        changed = true;
                    }
                    else if (!ignored && at >= 0)
                    {
                        list.RemoveAt(at);
                        changed = true;
                    }
                }
                if (!changed)
                    return;
                health.Ignored = list.Count == 0 ? null : list;
                _file.HealthCheck = health;
                DataFile.Save(FilePath, _file);
            }
        }
        finally
        {
            if (changed)
                HealthIgnoredChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Remembers when the health check ran and saves user.json (D18-5).</summary>
    public void SetHealthLastRun(DateTimeOffset when)
    {
        lock (_gate)
        {
            var health = _file.HealthCheck ?? new HealthCheckData();
            health.LastRun = when;
            _file.HealthCheck = health;
            DataFile.Save(FilePath, _file);
        }
    }

    /// <summary>1 to 5, or 0 when not rated.</summary>
    public int Rating(string? packageId) => Read(packageId, d => d.Rating);

    public void SetFavorite(IEnumerable<string> packageIds, bool favorite) => Update(packageIds, d => d.Favorite = favorite);

    /// <summary>Hidden from the Looks list (R1-15).</summary>
    public bool IsHidden(string? packageId) => Read(packageId, d => d.Hidden);

    public void SetHidden(IEnumerable<string> packageIds, bool hidden) => Update(packageIds, d => d.Hidden = hidden);

    /// <summary>Sets 1 to 5 stars; 0 clears the rating.</summary>
    public void SetRating(IEnumerable<string> packageIds, int rating)
    {
        var value = Math.Clamp(rating, 0, MaxRating);
        Update(packageIds, d => d.Rating = value);
    }

    /// <summary>The package's tags, in the order they were added.</summary>
    public IReadOnlyList<string> Tags(string? packageId) => Read(packageId, d => (IReadOnlyList<string>)d.Tags.ToList()) ?? [];

    /// <summary>Every tag in use with its package count, sorted by name.</summary>
    public IReadOnlyList<TagCount> AllTags()
    {
        lock (_gate)
        {
            return _file.Packages.Values
                .SelectMany(d => d.Tags)
                .GroupBy(t => t, StringComparer.OrdinalIgnoreCase)
                .Select(g => new TagCount(g.First(), g.Count()))
                .OrderBy(t => t.Tag, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>
    /// Tags the packages. Surrounding and repeated spaces are dropped, and a tag that is already in
    /// use keeps its existing spelling, so "Blonde" and "blonde" stay one tag.
    /// </summary>
    public void AddTag(IEnumerable<string> packageIds, string tag)
    {
        var name = Normalize(tag);
        if (name.Length == 0)
            return;
        name = AllTags().FirstOrDefault(t => string.Equals(t.Tag, name, StringComparison.OrdinalIgnoreCase))?.Tag ?? name;
        Update(packageIds, d =>
        {
            if (!d.Tags.Contains(name, StringComparer.OrdinalIgnoreCase))
                d.Tags.Add(name);
        });
    }

    public void RemoveTag(IEnumerable<string> packageIds, string tag) =>
        Update(packageIds, d => d.Tags.RemoveAll(t => string.Equals(t, Normalize(tag), StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Renames a tag on every package that has it; renaming onto an existing tag merges the two.
    /// Returns how many packages changed.
    /// </summary>
    public int RenameTag(string tag, string newName)
    {
        var to = Normalize(newName);
        if (to.Length == 0)
            return 0;
        var ids = WithTag(tag);
        var existing = AllTags().FirstOrDefault(t => string.Equals(t.Tag, to, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(t.Tag, Normalize(tag), StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            to = existing.Tag;
        Update(ids, d =>
        {
            var at = d.Tags.FindIndex(t => string.Equals(t, Normalize(tag), StringComparison.OrdinalIgnoreCase));
            d.Tags.RemoveAt(at);
            if (!d.Tags.Contains(to, StringComparer.OrdinalIgnoreCase))
                d.Tags.Insert(at, to);
        });
        return ids.Count;
    }

    /// <summary>Removes a tag from every package. Returns how many packages changed.</summary>
    public int DeleteTag(string tag)
    {
        var ids = WithTag(tag);
        RemoveTag(ids, tag);
        return ids.Count;
    }

    private List<string> WithTag(string tag)
    {
        var name = Normalize(tag);
        lock (_gate)
            return _file.Packages.Where(p => p.Value.Tags.Contains(name, StringComparer.OrdinalIgnoreCase)).Select(p => p.Key).ToList();
    }

    /// <summary>Where a disabled package was and its archive copy; null when it isn't disabled.</summary>
    public DisabledPackage? Disabled(string? fullName)
    {
        if (fullName is null)
            return null;
        lock (_gate)
            return _file.Disabled.TryGetValue(fullName, out var d) ? d : null;
    }

    /// <summary>Records packages as disabled, by full name.</summary>
    public void RecordDisabled(IEnumerable<(string FullName, DisabledPackage Info)> packages)
    {
        var list = packages.ToList();
        Mutate(() =>
        {
            foreach (var (fullName, info) in list)
                _file.Disabled[fullName] = info;
            return (list.Count > 0, list.Select(p => PackageIdOf(p.FullName)).ToList());
        });
    }

    /// <summary>Forgets that packages were disabled (they were enabled again).</summary>
    public void ClearDisabled(IEnumerable<string> fullNames)
    {
        var names = fullNames.ToList();
        Mutate(() =>
        {
            var removed = names.Where(n => _file.Disabled.Remove(n)).ToList();
            return (removed.Count > 0, removed.Select(PackageIdOf).ToList());
        });
    }

    /// <summary>Every strip of the package's versions, oldest first; empty when it was never stripped.</summary>
    public IReadOnlyList<StripRecord> Strips(string? packageId)
    {
        if (packageId is null)
            return [];
        lock (_gate)
            return _file.Strips.TryGetValue(packageId, out var list) ? list.ToList() : [];
    }

    /// <summary>The archive copy every strip record points at, as full paths (D16-1 leaves these where they are).</summary>
    public IReadOnlySet<string> StripArchiveCopies()
    {
        lock (_gate)
            return _file.Strips.Values.SelectMany(list => list)
                .Where(r => !string.IsNullOrWhiteSpace(r.ArchiveCopy))
                .Select(r =>
                {
                    try
                    {
                        return Path.GetFullPath(r.ArchiveCopy);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        return r.ArchiveCopy;
                    }
                })
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The strip in place on this exact version; null when it isn't stripped.</summary>
    public StripRecord? ActiveStrip(string? fullName)
    {
        if (fullName is null)
            return null;
        lock (_gate)
            return _file.Strips.TryGetValue(PackageIdOf(fullName), out var list)
                ? list.LastOrDefault(r => r.IsActive && string.Equals(r.FullName, fullName, StringComparison.OrdinalIgnoreCase))
                : null;
    }

    /// <summary>
    /// Logs a strip. Stripping a version that is stripped already adds to that strip: the record
    /// keeps the first date and original, and gains the new dependencies.
    /// </summary>
    public void RecordStrip(StripRecord record)
    {
        var id = PackageIdOf(record.FullName);
        Mutate(() =>
        {
            if (!_file.Strips.TryGetValue(id, out var list))
                _file.Strips[id] = list = [];
            var active = list.LastOrDefault(r => r.IsActive && string.Equals(r.FullName, record.FullName, StringComparison.OrdinalIgnoreCase));
            if (active is null)
            {
                list.Add(record);
            }
            else
            {
                active.Dependencies.AddRange(record.Dependencies.Where(d => !active.Dependencies.Any(a => string.Equals(a.Name, d.Name, StringComparison.OrdinalIgnoreCase))));
                if (record.CodeFiles is { Count: > 0 } code)
                    active.CodeFiles = [.. (active.CodeFiles ?? []).Concat(code).Distinct(StringComparer.OrdinalIgnoreCase)];
                if (record.PreloadMorphs is not null)
                    active.PreloadMorphs = record.PreloadMorphs;
                active.StrippedSha256 = record.StrippedSha256;
            }
            return (true, [id]);
        });
    }

    /// <summary>Marks the strips of these versions restored (their originals were put back).</summary>
    public void MarkStripsRestored(IEnumerable<string> fullNames, DateTimeOffset when, bool byDisable = false)
    {
        var names = fullNames.ToList();
        Mutate(() =>
        {
            var ids = new List<string>();
            foreach (var name in names)
            {
                if (!_file.Strips.TryGetValue(PackageIdOf(name), out var list))
                    continue;
                foreach (var r in list.Where(r => r.IsActive && string.Equals(r.FullName, name, StringComparison.OrdinalIgnoreCase)))
                {
                    r.RestoredAt = when;
                    r.EndedByDisable = byDisable;
                    ids.Add(PackageIdOf(name));
                }
            }
            return (ids.Count > 0, ids);
        });
    }

    /// <summary>A stripped version was changed again by Var Manager (de-bloated): remember its new SHA-256.</summary>
    public void UpdateStrippedHash(string fullName, string sha256)
    {
        Mutate(() =>
        {
            if (!_file.Strips.TryGetValue(PackageIdOf(fullName), out var list)
                || list.LastOrDefault(r => r.IsActive && string.Equals(r.FullName, fullName, StringComparison.OrdinalIgnoreCase)) is not { } active)
                return (false, []);
            active.StrippedSha256 = sha256;
            return (true, [PackageIdOf(fullName)]);
        });
    }

    /// <summary>"Creator.Package" from "Creator.Package.12"; the name itself if it has no version.</summary>
    private static string PackageIdOf(string fullName) =>
        Shared.PackageName.TryParseFullName(fullName, out var name, out _) ? $"{name.Creator}.{name.Package}" : fullName;

    /// <summary>Every collection with its package count, sorted by name; empty ones too.</summary>
    public IReadOnlyList<CollectionCount> AllCollections()
    {
        lock (_gate)
            return _file.Collections.Select(c => new CollectionCount(c.Name, c.Packages.Count)).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The collections each package is in, for building many rows at once.</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> CollectionsByPackage()
    {
        lock (_gate)
        {
            return _file.Collections
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .SelectMany(c => c.Packages.Select(id => (Id: id, c.Name)))
                .GroupBy(x => x.Id, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(x => x.Name).ToList(), StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>The collections a package is in, sorted by name.</summary>
    public IReadOnlyList<string> CollectionsOf(string? packageId)
    {
        if (packageId is null)
            return [];
        lock (_gate)
        {
            return _file.Collections
                .Where(c => c.Packages.Contains(packageId, StringComparer.OrdinalIgnoreCase))
                .Select(c => c.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <summary>Creates an empty collection; false when the name is empty or already taken.</summary>
    public bool CreateCollection(string name)
    {
        var created = false;
        Mutate(() =>
        {
            var n = Normalize(name);
            if (n.Length > 0 && FindCollection(n) is null)
            {
                _file.Collections.Add(new CollectionData { Name = n });
                created = true;
            }
            return (created, []);
        });
        return created;
    }

    /// <summary>Adds the packages to a collection, creating it if needed.</summary>
    public void AddToCollection(IEnumerable<string> packageIds, string name)
    {
        var n = Normalize(name);
        if (n.Length == 0)
            return;
        Mutate(() =>
        {
            var collection = FindCollection(n);
            var created = collection is null;
            if (collection is null)
                _file.Collections.Add(collection = new CollectionData { Name = n });
            var added = packageIds.Where(id => !collection.Packages.Contains(id, StringComparer.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            collection.Packages.AddRange(added);
            return (added.Count > 0 || created, added);
        });
    }

    public void RemoveFromCollection(IEnumerable<string> packageIds, string name) => Mutate(() =>
    {
        var collection = FindCollection(Normalize(name));
        if (collection is null)
            return (false, []);
        var ids = new HashSet<string>(packageIds, StringComparer.OrdinalIgnoreCase);
        var removed = collection.Packages.Where(ids.Contains).ToList();
        collection.Packages.RemoveAll(ids.Contains);
        return (removed.Count > 0, removed);
    });

    /// <summary>
    /// Renames a collection; renaming onto an existing one merges the two. Returns the number of
    /// packages in the renamed collection.
    /// </summary>
    public int RenameCollection(string name, string newName)
    {
        var to = Normalize(newName);
        var count = 0;
        Mutate(() =>
        {
            var collection = FindCollection(Normalize(name));
            if (collection is null || to.Length == 0 || collection.Name == to)
                return (false, []);
            count = collection.Packages.Count;
            var target = FindCollection(to);
            if (target is null || target == collection)
            {
                collection.Name = to;
            }
            else
            {
                target.Packages.AddRange(collection.Packages.Where(id => !target.Packages.Contains(id, StringComparer.OrdinalIgnoreCase)));
                _file.Collections.Remove(collection);
            }
            return (true, collection.Packages.ToList());
        });
        return count;
    }

    /// <summary>Deletes a collection (never the packages). Returns how many packages were in it.</summary>
    public int DeleteCollection(string name)
    {
        var count = 0;
        Mutate(() =>
        {
            var collection = FindCollection(Normalize(name));
            if (collection is null)
                return (false, []);
            _file.Collections.Remove(collection);
            count = collection.Packages.Count;
            return (true, collection.Packages.ToList());
        });
        return count;
    }

    private CollectionData? FindCollection(string name) =>
        _file.Collections.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Changes the collections under the lock, saves and raises <see cref="Changed"/> with the
    /// packages whose collections changed (possibly none, when only the list of collections did).
    /// </summary>
    private void Mutate(Func<(bool Changed, IReadOnlyCollection<string> Ids)> change)
    {
        (bool Changed, IReadOnlyCollection<string> Ids) result = (false, []);
        try
        {
            lock (_gate)
            {
                result = change();
                if (result.Changed)
                    DataFile.Save(FilePath, _file);
            }
        }
        finally
        {
            if (result.Changed)
                Changed?.Invoke(this, result.Ids);
        }
    }

    /// <summary>
    /// The note that shows on this version of the package (D16-2): the version's own note, else the
    /// note for every version; null when there is none. A null version gets the note for every version.
    /// </summary>
    public string? Note(string? packageId, int? version) => Read(packageId, d => NoteOf(d, version));

    /// <summary>Whether this version has a note of its own, rather than the note for every version.</summary>
    public bool HasVersionNote(string? packageId, int? version) =>
        version is { } v && Read(packageId, d => d.VersionNotes?.ContainsKey(Key(v)) == true);

    /// <summary>The note for every version of the package; null when there is none.</summary>
    public string? SharedNote(string? packageId) => Read(packageId, d => d.Note);

    /// <summary>
    /// Sets the note that shows on each package version and saves user.json at once (notes never go
    /// through the pending queue). With <paramref name="versionOnly"/> (and a version), the note is
    /// stored for that version only; otherwise it is the note for every version, and a version-only
    /// note on that version is removed so the shared one shows. Empty text clears the note that
    /// shows: the version's own note if it has one, else the note for every version.
    /// </summary>
    public void SetNote(IEnumerable<(string PackageId, int? Version)> targets, string? text, bool versionOnly = false)
    {
        var note = NormalizeNote(text);
        var list = targets.Where(t => !string.IsNullOrEmpty(t.PackageId)).ToList();
        if (list.Count == 0)
            return;
        var byId = list.GroupBy(t => t.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(t => t.Version).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);
        Update(byId.Keys, (id, d) =>
        {
            foreach (var version in byId[id])
                SetNoteOn(d, version, note, versionOnly);
        });
    }

    /// <summary>Clears the note that shows on each version (see <see cref="SetNote"/>).</summary>
    public void ClearNote(IEnumerable<(string PackageId, int? Version)> targets) => SetNote(targets, null);

    private static void SetNoteOn(PackageUserData d, int? version, string? note, bool versionOnly)
    {
        var hasOwn = version is { } v0 && d.VersionNotes?.ContainsKey(Key(v0)) == true;
        if (note is null)
        {
            if (hasOwn)
                d.VersionNotes!.Remove(Key(version!.Value));
            else
                d.Note = null;
        }
        else if (versionOnly && version is { } v)
        {
            (d.VersionNotes ??= [])[Key(v)] = note;
        }
        else
        {
            d.Note = note;
            if (hasOwn)
                d.VersionNotes!.Remove(Key(version!.Value));
        }
        if (d.VersionNotes is { Count: 0 })
            d.VersionNotes = null;
    }

    private static string? NoteOf(PackageUserData d, int? version) =>
        version is { } v && d.VersionNotes is { } notes && notes.TryGetValue(Key(v), out var own) ? own : d.Note;

    private static string Key(int version) => version.ToString(CultureInfo.InvariantCulture);

    private static bool IsPlainKey(string key) =>
        int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version) && key == Key(version);

    /// <summary>Trims a note and unifies line breaks; null when nothing is left. Inner spacing is kept.</summary>
    public static string? NormalizeNote(string? note)
    {
        var text = (note ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// Drops blank version notes and writes version keys plainly ("03" becomes "3"). A key that isn't a
    /// version number is kept untouched, so nothing is lost, but it never shows; it is reported.
    /// </summary>
    private static Dictionary<string, string>? TidyVersionNotes(string packageId, Dictionary<string, string>? notes, List<string> warnings)
    {
        if (notes is null)
            return null;
        var tidy = new Dictionary<string, string>();
        var kept = notes.Select(n => (n.Key, Text: NormalizeNote(n.Value))).Where(n => n.Text is not null).ToList();
        // Keys already written plainly ("2") first, so they keep their slot over "02" or " 2".
        foreach (var (key, text) in kept.OrderBy(n => IsPlainKey(n.Key) ? 0 : 1))
        {
            if (!int.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var version))
            {
                tidy[key] = text!;
                warnings.Add($"{packageId}: version note under \"{key}\" skipped, it isn't a version number.");
            }
            else if (!tidy.ContainsKey(Key(version)))
            {
                tidy[Key(version)] = text!;
            }
            else
            {
                // Two keys for the same version: the second is kept as it is, never shown, so nothing is lost.
                tidy[key] = text!;
                warnings.Add($"{packageId}: version note under \"{key}\" skipped, version {Key(version)} already has one.");
            }
        }
        return tidy.Count == 0 ? null : tidy;
    }

    /// <summary>Trims a tag and collapses runs of whitespace to one space.</summary>
    public static string Normalize(string? tag) =>
        string.Join(' ', (tag ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The manual look choice for a Creator.Package, or None.</summary>
    public LookOverride LookOverride(string? packageId) => Read(packageId, d => d.Look);

    /// <summary>Sets (or with None, clears) the manual look choice and saves user.json.</summary>
    public void SetLookOverride(string packageId, LookOverride value) => Update([packageId], d => d.Look = value);

    /// <summary>The package type the user chose for a Creator.Package (D16-1), or null when the type rule decides.</summary>
    public string? SortType(string? packageId) => Read(packageId, d => d.SortType);

    /// <summary>Sets (or with null, clears) the chosen package type of each package and saves user.json. Moves nothing.</summary>
    public void SetSortType(IEnumerable<string> packageIds, string? typeId)
    {
        var value = string.IsNullOrWhiteSpace(typeId) ? null : typeId.Trim();
        Update(packageIds, d => d.SortType = value);
    }

    /// <summary>Whether the user switched off the "Can be de-bloated" badge for a Creator.Package (D14-8).</summary>
    public bool BundleAccepted(string? packageId) => Read(packageId, d => d.BundleAccepted);

    /// <summary>Switches the "Can be de-bloated" badge off (true) or back on for a Creator.Package and saves user.json.</summary>
    public void SetBundleAccepted(string packageId, bool accepted) => Update([packageId], d => d.BundleAccepted = accepted);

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
    private void Update(IEnumerable<string> packageIds, Action<PackageUserData> change) =>
        Update(packageIds, (_, data) => change(data));

    private void Update(IEnumerable<string> packageIds, Action<string, PackageUserData> change)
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
                    change(id, data);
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
