using System.Text.Json;

namespace VarManager.Core.Data;

/// <summary>Every data file carries a schema version so older files can be migrated on load.</summary>
public interface IVersionedData
{
    int SchemaVersion { get; set; }
}

public enum DataFileLoadStatus
{
    /// <summary>The file was read normally.</summary>
    Loaded,

    /// <summary>The file was unreadable; the previous version (.bak) was used.</summary>
    LoadedFromBackup,

    /// <summary>Neither the file nor a backup exists; defaults were used.</summary>
    Missing,

    /// <summary>The file and its backup were both unreadable; defaults were used.</summary>
    Unreadable,
}

public sealed record DataFileLoadResult<T>(T Value, DataFileLoadStatus Status, string? Error, string? PreservedCorruptFile);

/// <summary>
/// Load and save rules shared by every file in VarManagerData (CLAUDE.md, "Data storage"):
/// save to a temp file and atomically replace, keeping the previous version as .bak;
/// a corrupt file never crashes the app, falls back to .bak, and is kept aside, never deleted.
/// </summary>
public static class DataFile
{
    public const string BackupSuffix = ".bak";
    public const string TempSuffix = ".tmp";

    public static DataFileLoadResult<T> Load<T>(string path, Func<T> createDefault)
        where T : class, IVersionedData
    {
        var backupPath = path + BackupSuffix;

        if (!File.Exists(path) && !File.Exists(backupPath))
            return new DataFileLoadResult<T>(createDefault(), DataFileLoadStatus.Missing, null, null);

        string? error = null;
        string? preserved = null;

        if (File.Exists(path))
        {
            if (TryRead<T>(path, out var value, out error))
                return new DataFileLoadResult<T>(value, DataFileLoadStatus.Loaded, null, null);

            // Move the unreadable file aside so the next save can't overwrite the evidence.
            preserved = PreserveCorrupt(path);
        }

        if (File.Exists(backupPath))
        {
            if (TryRead<T>(backupPath, out var backup, out var backupError))
                return new DataFileLoadResult<T>(backup, DataFileLoadStatus.LoadedFromBackup, error, preserved);

            error = error is null ? backupError : $"{error}; backup: {backupError}";
        }

        return new DataFileLoadResult<T>(createDefault(), DataFileLoadStatus.Unreadable, error, preserved);
    }

    public static void Save<T>(string path, T value)
        where T : class, IVersionedData
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = path + TempSuffix;
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, value, JsonDefaults.DataFile);
            stream.Flush(flushToDisk: true);
        }

        if (File.Exists(path))
            File.Replace(tempPath, path, path + BackupSuffix, ignoreMetadataErrors: true);
        else
            File.Move(tempPath, path);
    }

    private static bool TryRead<T>(string path, out T value, out string? error)
        where T : class
    {
        try
        {
            using var stream = File.OpenRead(path);
            var result = JsonSerializer.Deserialize<T>(stream, JsonDefaults.DataFile);
            if (result is null)
            {
                value = null!;
                error = $"{Path.GetFileName(path)} is empty or null";
                return false;
            }
            value = result;
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            value = null!;
            error = $"{Path.GetFileName(path)}: {ex.Message}";
            return false;
        }
    }

    private static string? PreserveCorrupt(string path)
    {
        var target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
        for (var i = 1; File.Exists(target); i++)
            target = $"{path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}-{i}";
        try
        {
            File.Move(path, target);
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
