using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VarManager.Core.Data;

/// <summary>Every data file carries a schema version so older files can be migrated on load.</summary>
public interface IVersionedData
{
    int SchemaVersion { get; set; }
}

/// <summary>Upgrades a file's JSON from <see cref="FromVersion"/> to the next version, in place.</summary>
public sealed record DataFileMigration(int FromVersion, Action<JsonObject> Apply);

public enum DataFileLoadStatus
{
    /// <summary>The file was read normally.</summary>
    Loaded,

    /// <summary>The file was from an older schema and was migrated in memory.</summary>
    Migrated,

    /// <summary>The file was written by a newer version of the app; a copy was kept before using it.</summary>
    LoadedNewerVersion,

    /// <summary>The file was unreadable; the previous version (.bak) was used.</summary>
    LoadedFromBackup,

    /// <summary>Neither the file nor a backup exists; defaults were used.</summary>
    Missing,

    /// <summary>The file and its backup were both unreadable; defaults were used.</summary>
    Unreadable,
}

public sealed record DataFileLoadResult<T>(
    T Value,
    DataFileLoadStatus Status,
    string? Error,
    string? PreservedFile,
    int? FileSchemaVersion = null);

/// <summary>
/// Load and save rules shared by every file in VarManagerData (CLAUDE.md, "Data storage"):
/// save to a temp file and atomically replace, keeping the previous version as .bak;
/// older schemas are migrated in code; a corrupt file never crashes the app, falls back
/// to .bak, and is kept aside, never deleted.
/// </summary>
public static class DataFile
{
    public const string BackupSuffix = ".bak";
    public const string TempSuffix = ".tmp";

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static DataFileLoadResult<T> Load<T>(
        string path,
        Func<T> createDefault,
        int currentVersion = 1,
        IEnumerable<DataFileMigration>? migrations = null)
        where T : class, IVersionedData
    {
        var steps = (migrations ?? []).ToDictionary(m => m.FromVersion);
        var backupPath = path + BackupSuffix;

        if (!File.Exists(path) && !File.Exists(backupPath))
            return new DataFileLoadResult<T>(createDefault(), DataFileLoadStatus.Missing, null, null);

        string? error = null;
        string? preserved = null;

        if (File.Exists(path))
        {
            if (TryRead<T>(path, currentVersion, steps, out var read, out error))
                return read with { PreservedFile = read.Status == DataFileLoadStatus.LoadedNewerVersion ? PreserveNewer(path, read.FileSchemaVersion) : null };

            // Move the unreadable file aside so the next save can't overwrite the evidence.
            preserved = PreserveCorrupt(path);
        }

        if (File.Exists(backupPath))
        {
            if (TryRead<T>(backupPath, currentVersion, steps, out var backup, out var backupError))
                return backup with { Status = DataFileLoadStatus.LoadedFromBackup, Error = error, PreservedFile = preserved };

            error = error is null ? backupError : $"{error}; backup: {backupError}";
        }

        return new DataFileLoadResult<T>(createDefault(), DataFileLoadStatus.Unreadable, error, preserved);
    }

    /// <param name="compact">One line, nulls left out: for large machine-written files like index.json.</param>
    public static void Save<T>(string path, T value, bool compact = false)
        where T : class, IVersionedData
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + TempSuffix;
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, value, compact ? JsonDefaults.JsonLines : JsonDefaults.DataFile);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
            File.Replace(tempPath, path, path + BackupSuffix, ignoreMetadataErrors: true);
        else
            File.Move(tempPath, path);
    }

    /// <summary>
    /// Writes a file's bytes the way <see cref="Save{T}"/> does: to a temp file, then atomically replacing
    /// the old one and keeping it as .bak. For restoring a backed-up data file exactly as it was (D18-4).
    /// </summary>
    public static void SaveBytes(string path, byte[] content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + TempSuffix;
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.WriteThrough))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
            File.Replace(tempPath, path, path + BackupSuffix, ignoreMetadataErrors: true);
        else
            File.Move(tempPath, path);
    }

    private static bool TryRead<T>(
        string path,
        int currentVersion,
        IReadOnlyDictionary<int, DataFileMigration> migrations,
        out DataFileLoadResult<T> result,
        out string? error)
        where T : class, IVersionedData
    {
        result = null!;
        try
        {
            JsonNode? node;
            using (var stream = File.OpenRead(path))
                node = JsonNode.Parse(stream, NodeOptions, DocumentOptions);

            if (node is not JsonObject root)
            {
                error = $"{Path.GetFileName(path)} does not contain a JSON object";
                return false;
            }

            var fileVersion = ReadVersion(root);
            var status = DataFileLoadStatus.Loaded;
            if (fileVersion < currentVersion)
            {
                for (var v = fileVersion; v < currentVersion; v++)
                {
                    if (!migrations.TryGetValue(v, out var step))
                    {
                        error = $"{Path.GetFileName(path)}: no migration from schema version {v}";
                        return false;
                    }
                    step.Apply(root);
                }
                status = DataFileLoadStatus.Migrated;
            }
            else if (fileVersion > currentVersion)
            {
                status = DataFileLoadStatus.LoadedNewerVersion;
            }

            root["schemaVersion"] = currentVersion;
            var value = root.Deserialize<T>(JsonDefaults.DataFile);
            if (value is null)
            {
                error = $"{Path.GetFileName(path)} is empty or null";
                return false;
            }

            result = new DataFileLoadResult<T>(value, status, null, null, fileVersion);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException or FormatException)
        {
            error = $"{Path.GetFileName(path)}: {ex.Message}";
            return false;
        }
    }

    /// <summary>A missing schemaVersion means the first schema. Accepts numbers written as strings.</summary>
    private static int ReadVersion(JsonObject root)
    {
        var node = root["schemaVersion"];
        if (node is null)
            return 1;
        if (node is JsonValue value && value.TryGetValue<int>(out var number))
            return number;
        if (node is JsonValue text && text.TryGetValue<string>(out var s) && int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new FormatException($"schemaVersion is not a number: {node.ToJsonString()}");
    }

    private static string? PreserveCorrupt(string path) =>
        MoveOrCopyAside(path, $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}", move: true);

    /// <summary>
    /// A file from a newer app version may hold fields this version drops on save; keep a copy.
    /// </summary>
    private static string? PreserveNewer(string path, int? version) =>
        MoveOrCopyAside(path, $"{path}.schema-v{version}", move: false);

    /// <summary>
    /// Keeps a copy of a file that loaded but holds values that couldn't be read, before a save drops them; the same
    /// content isn't copied twice. Null when there is nothing to copy or it can't be.
    /// </summary>
    internal static string? PreserveDamaged(string path) =>
        MoveOrCopyAside(path, $"{path}.corrupt-{File.GetLastWriteTime(path):yyyyMMdd-HHmmss}", move: false);

    private static string? MoveOrCopyAside(string path, string target, bool move)
    {
        var candidate = target;
        for (var i = 1; File.Exists(candidate); i++)
        {
            if (!move)
                return candidate; // already kept on an earlier start
            candidate = $"{target}-{i}";
        }
        try
        {
            if (move)
                File.Move(path, candidate);
            else
                File.Copy(path, candidate);
            return candidate;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
