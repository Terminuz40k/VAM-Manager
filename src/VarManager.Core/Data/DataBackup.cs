using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Settings;

namespace VarManager.Core.Data;

/// <summary>Why a backup was made. Strings, not an enum, so a newer value reads in an older app.</summary>
public static class BackupReasons
{
    public const string Manual = "manual";
    public const string Daily = "daily";
    public const string BeforeApply = "before-apply";
    public const string BeforeRestore = "before-restore";
}

/// <summary>One file in a backup: its path inside the data folder, size and SHA-256.</summary>
public sealed class BackupFileEntry
{
    /// <summary>Relative to VarManagerData, with forward slashes: "user.json", "TextureStaging/studio/jobs/x.json".</summary>
    public string Path { get; set; } = "";

    public long Size { get; set; }

    public string Sha256 { get; set; } = "";
}

/// <summary>
/// manifest.json inside every backup zip (D18-4). Its <see cref="Kind"/> is how Var Manager recognises
/// a backup it made: only those are ever listed, restored or pruned.
/// </summary>
public sealed class BackupManifest : IVersionedData
{
    public const int CurrentSchemaVersion = 1;
    public const string ExpectedKind = "var-manager-backup";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>Empty unless set: a manifest without the expected kind isn't one Var Manager made.</summary>
    public string Kind { get; set; } = "";

    /// <summary>The app version that made it.</summary>
    public string AppVersion { get; set; } = "";

    public DateTimeOffset Created { get; set; }

    /// <summary><see cref="BackupReasons"/>.</summary>
    public string Reason { get; set; } = "";

    public List<BackupFileEntry> Files { get; set; } = [];
}

/// <summary>A backup found in the backup folder.</summary>
public sealed record BackupInfo(string Path, BackupManifest Manifest)
{
    public DateTimeOffset Created => Manifest.Created;

    public long TotalSize => Manifest.Files.Sum(f => f.Size);
}

/// <summary>What a restore wrote, and the backup of the data it replaced.</summary>
public sealed record RestoreResult(BackupInfo SafetyBackup, IReadOnlyList<string> Restored);

/// <summary>A backup or restore that couldn't be done, with a message for the user.</summary>
public sealed class BackupException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Backs up the data that can't be downloaded again (D18-4): settings, your tags and marks (user.json),
/// the pending queue, the action log, the Texture Studio's history and saved job
/// files, and the Package Builder's projects. Not the index, thumbnails, caches or packages: a Refresh rebuilds those.
/// <para>
/// Each backup is one zip, "VarManager backup yyyy-MM-dd HHmmss.zip", in a folder the user picks, with a
/// manifest (app version, date, each file's size and SHA-256). It is written under a temp name and renamed
/// when complete, so a half-written backup is never listed. Pruning only deletes zips in that folder whose
/// manifest says Var Manager made them.
/// </para>
/// </summary>
public static class DataBackup
{
    public const string FilePrefix = "VarManager backup ";
    public const string Extension = ".zip";
    public const string PartialSuffix = ".partial";
    public const string ManifestName = "manifest.json";

    /// <summary>The data files backed up from the top of VarManagerData.</summary>
    public static readonly string[] DataFiles =
    [
        "settings.json", "user.json", "pending.json", "actions.jsonl", "studiohistory.json",
        // The Cleanup tab's choices per look (T9-2): what the user unticked can't be rebuilt.
        TextureSets.CleanupChoicesStore.FileName,
        // The Skin Builder's tray (T13-2): which maps the user gathered and the kinds they set can't be rebuilt.
        SkinBuilder.SkinTrayStore.FileName,
        SkinBuilder.SkinGridStore.FileName,
        // The user's slider profiles and the sets they are attached to (T13-4).
        SkinBuilder.SkinProfileStore.FileName,
    ];

    /// <summary>
    /// Where Texture Studio's Save puts job files, relative to VarManagerData
    /// (TextureStudioPaths.JobsFolder: TextureStaging\studio\jobs). Its *.json files are backed up.
    /// </summary>
    public const string JobsFolder = "TextureStaging/studio/jobs";

    /// <summary>How long after the last backup the daily one is due.</summary>
    public static readonly TimeSpan DailyInterval = TimeSpan.FromHours(24);

    private const string NameFormat = "yyyy-MM-dd HHmmss";

    /// <summary>The files there are to back up now, relative paths with forward slashes.</summary>
    public static IReadOnlyList<string> FilesToBackUp(string dataDirectory)
    {
        var files = DataFiles.Where(f => File.Exists(Path.Combine(dataDirectory, f))).ToList();
        foreach (var (folder, pattern) in Folders)
        {
            var path = Path.Combine(dataDirectory, folder);
            if (Directory.Exists(path))
            {
                files.AddRange(Directory.GetFiles(path, pattern, SearchOption.TopDirectoryOnly)
                    .Select(f => $"{folder}/{Path.GetFileName(f)}")
                    .Order(StringComparer.OrdinalIgnoreCase));
            }
        }
        return files;
    }

    /// <summary>
    /// The Cleanup tab's painted masks (T9-2b), relative to VarManagerData: the user's painting, which
    /// can't be rebuilt. Its *.png files are backed up.
    /// </summary>
    public const string CleanupMasksFolder = TextureSets.CleanupChoicesStore.MasksFolderName;

    /// <summary>
    /// The Package Builder's saved projects (D17-2), relative to VarManagerData: one *.json per project,
    /// the user's own choices of files and metadata.
    /// </summary>
    public const string PackageProjectsFolder = Builder.PackageProjectStore.FolderName;

    /// <summary>Folders whose files (one pattern, top level only) are backed up besides the data files.</summary>
    private static readonly (string Folder, string Pattern)[] Folders =
        [(JobsFolder, "*.json"), (CleanupMasksFolder, "*.png"), (PackageProjectsFolder, "*.json")];

    /// <summary>True for a path a backup may hold: a data file, a job file in the jobs folder, or a painted mask.</summary>
    public static bool IsBackupPath(string relative)
    {
        if (DataFiles.Contains(relative, StringComparer.OrdinalIgnoreCase))
            return true;
        foreach (var (folder, pattern) in Folders)
        {
            if (!relative.StartsWith(folder + "/", StringComparison.OrdinalIgnoreCase))
                continue;
            var name = relative[(folder.Length + 1)..];
            return name.Length > 0
                && name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase)
                && name.IndexOfAny(['/', '\\', ':']) < 0
                && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
        }
        return false;
    }

    /// <summary>Throws a <see cref="BackupException"/> saying what's wrong when backups can't go to this folder.</summary>
    public static string CheckFolder(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            throw new BackupException("No backup folder is chosen. Choose one in Settings, under Backup.");
        if (!Path.IsPathFullyQualified(folder))
            throw new BackupException($"The backup folder \"{folder}\" isn't a full path. Choose the folder again in Settings, under Backup.");
        if (!Directory.Exists(folder))
            throw new BackupException(
                $"The backup folder \"{folder}\" can't be found. If it's on a USB drive, a network drive or Google Drive, " +
                "check that it's connected and Google Drive for desktop is running, or choose another folder in Settings, under Backup.");
        return Path.GetFullPath(folder);
    }

    /// <summary>
    /// Backs the data folder up into <paramref name="targetFolder"/>. Throws <see cref="BackupException"/>
    /// when the folder is missing or the backup can't be written; nothing half-written is left listed.
    /// </summary>
    public static BackupInfo Create(string dataDirectory, string? targetFolder, string appVersion, string reason, DateTimeOffset now)
    {
        var folder = CheckFolder(targetFolder);
        var stem = FilePrefix + now.ToLocalTime().ToString(NameFormat, CultureInfo.InvariantCulture);
        var final = Path.Combine(folder, stem + Extension);
        for (var n = 2; File.Exists(final) || File.Exists(final + PartialSuffix); n++)
            final = Path.Combine(folder, $"{stem} ({n}){Extension}");
        var partial = final + PartialSuffix;

        var manifest = new BackupManifest { Kind = BackupManifest.ExpectedKind, AppVersion = appVersion, Created = now, Reason = reason };
        try
        {
            using (var stream = new FileStream(partial, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
                {
                    foreach (var relative in FilesToBackUp(dataDirectory))
                    {
                        byte[] content;
                        try
                        {
                            content = ReadShared(Path.Combine(dataDirectory, relative));
                            if (string.Equals(relative, "actions.jsonl", StringComparison.OrdinalIgnoreCase))
                                content = WholeLines(content);
                        }
                        catch (FileNotFoundException)
                        {
                            continue; // removed since it was listed
                        }
                        catch (DirectoryNotFoundException)
                        {
                            continue;
                        }
                        var entry = zip.CreateEntry(relative, CompressionLevel.Optimal);
                        using (var entryStream = entry.Open())
                            entryStream.Write(content);
                        manifest.Files.Add(new BackupFileEntry
                        {
                            Path = relative,
                            Size = content.Length,
                            Sha256 = Convert.ToHexStringLower(SHA256.HashData(content)),
                        });
                    }
                    var manifestEntry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
                    using var manifestStream = manifestEntry.Open();
                    JsonSerializer.Serialize(manifestStream, manifest, JsonDefaults.DataFile);
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(partial, final);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(partial);
            throw new BackupException($"The backup couldn't be written to \"{folder}\": {ex.Message}", ex);
        }
        catch
        {
            TryDelete(partial);
            throw;
        }
        return new BackupInfo(final, manifest);
    }

    /// <summary>
    /// The backups Var Manager made in this folder, newest first. Other files, half-written backups and
    /// zips without a valid manifest are left out. A missing folder lists nothing.
    /// </summary>
    public static IReadOnlyList<BackupInfo> List(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return [];
        var found = new List<BackupInfo>();
        foreach (var path in Candidates(folder))
        {
            if (ReadManifest(path) is { } manifest)
                found.Add(new BackupInfo(path, manifest));
        }
        return found.OrderByDescending(b => b.Created).ThenByDescending(b => b.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The time of the newest backup Var Manager made in the folder, or null.</summary>
    public static DateTimeOffset? LastBackupTime(string? folder) => List(folder).FirstOrDefault()?.Created;

    /// <summary>A daily backup is due when there is none, or the newest is a day old.</summary>
    public static bool IsDailyDue(DateTimeOffset? last, DateTimeOffset now) => last is null || now - last.Value >= DailyInterval;

    /// <summary>
    /// Deletes all but the newest <paramref name="keep"/> backups in the folder. Only zips whose manifest
    /// says Var Manager made them are ever deleted; returns their paths. The newest daily backup and the
    /// newest one made with Back up now are always kept, so a run of Applies can't push them all out.
    /// </summary>
    public static IReadOnlyList<string> Prune(string? folder, int keep)
    {
        keep = Math.Max(1, keep);
        var all = List(folder);
        var protectedPaths = new[] { BackupReasons.Daily, BackupReasons.Manual }
            .Select(reason => all.FirstOrDefault(b => b.Manifest.Reason == reason)?.Path)
            .Where(p => p is not null)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var deleted = new List<string>();
        foreach (var backup in all.Skip(keep).Where(b => !protectedPaths.Contains(b.Path)))
        {
            try
            {
                File.Delete(backup.Path);
                deleted.Add(backup.Path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Locked by a sync client, perhaps: the next backup tries again.
            }
        }
        return deleted;
    }

    /// <summary>
    /// Restores files from a backup into the data folder. The current data is backed up into
    /// <paramref name="targetFolder"/> first; if that fails, nothing is restored. Every file is checked
    /// against the manifest before any is written, then written with the normal atomic save (temp file and
    /// replace, keeping .bak). A restored settings.json keeps the current backup settings, so restoring
    /// an older one doesn't turn backups off. The caller reloads the app's data afterwards.
    /// </summary>
    /// <param name="only">The files to restore (relative paths, as in the manifest); null restores all.</param>
    public static RestoreResult Restore(
        string backupPath, string dataDirectory, string? targetFolder, string appVersion, DateTimeOffset now,
        IReadOnlyCollection<string>? only = null)
    {
        var contents = ReadVerified(backupPath, only);
        var safety = Create(dataDirectory, targetFolder, appVersion, BackupReasons.BeforeRestore, now);
        var restored = new List<string>();
        try
        {
            foreach (var (relative, content) in contents)
            {
                var path = Path.Combine(dataDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
                var bytes = string.Equals(relative, "settings.json", StringComparison.OrdinalIgnoreCase)
                    ? KeepBackupSettings(content, path)
                    : content;
                DataFile.SaveBytes(path, bytes);
                restored.Add(relative);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new BackupException(
                $"Restoring stopped after {restored.Count} of {contents.Count} files: {ex.Message} " +
                $"The data from before the restore is in \"{safety.Path}\".", ex);
        }
        return new RestoreResult(safety, restored);
    }

    /// <summary>Reads the backup's files and checks each against the manifest's size and SHA-256.</summary>
    private static List<(string Relative, byte[] Content)> ReadVerified(string backupPath, IReadOnlyCollection<string>? only)
    {
        try
        {
            using var zip = ZipFile.OpenRead(backupPath);
            var manifest = ReadManifest(zip) ?? throw new BackupException($"\"{Path.GetFileName(backupPath)}\" isn't a Var Manager backup.");
            var wanted = only is null ? null : new HashSet<string>(only, StringComparer.OrdinalIgnoreCase);
            var result = new List<(string, byte[])>();
            foreach (var file in manifest.Files)
            {
                if (wanted is not null && !wanted.Contains(file.Path))
                    continue;
                if (!IsBackupPath(file.Path))
                    throw new BackupException($"The backup lists \"{file.Path}\", which isn't a Var Manager data file, so nothing was restored.");
                var entry = zip.GetEntry(file.Path) ?? throw new BackupException($"The backup is missing \"{file.Path}\", so nothing was restored.");
                using var stream = entry.Open();
                using var memory = new MemoryStream();
                stream.CopyTo(memory);
                var content = memory.ToArray();
                if (content.Length != file.Size || !string.Equals(Convert.ToHexStringLower(SHA256.HashData(content)), file.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new BackupException($"\"{file.Path}\" in the backup is damaged (it doesn't match the manifest), so nothing was restored.");
                result.Add((file.Path, content));
            }
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new BackupException($"The backup \"{Path.GetFileName(backupPath)}\" couldn't be read: {ex.Message}", ex);
        }
    }

    /// <summary>The restored settings.json with the current file's "backup" section, if there is one.</summary>
    private static byte[] KeepBackupSettings(byte[] restored, string currentPath)
    {
        try
        {
            if (!File.Exists(currentPath))
                return restored;
            var options = new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };
            var current = JsonNode.Parse(File.ReadAllBytes(currentPath), documentOptions: options) as JsonObject;
            var currentBackup = current is null ? null : Find(current, "backup");
            if (currentBackup is null)
                return restored;
            if (JsonNode.Parse(restored, documentOptions: options) is not JsonObject root)
                return restored;
            var key = root.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, "backup", StringComparison.OrdinalIgnoreCase)) ?? "backup";
            root[key] = currentBackup.DeepClone();
            return JsonSerializer.SerializeToUtf8Bytes(root, JsonDefaults.DataFile);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return restored; // an unreadable file can't lend its section; restore the backup's as it is
        }
    }

    private static JsonNode? Find(JsonObject root, string name) =>
        root.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static IEnumerable<string> Candidates(string folder)
    {
        try
        {
            return Directory.GetFiles(folder, FilePrefix + "*" + Extension, SearchOption.TopDirectoryOnly)
                .Where(p => p.EndsWith(Extension, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>The manifest of a zip Var Manager made, or null for anything else.</summary>
    public static BackupManifest? ReadManifest(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return ReadManifest(zip);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private static BackupManifest? ReadManifest(ZipArchive zip)
    {
        var entry = zip.GetEntry(ManifestName);
        if (entry is null)
            return null;
        try
        {
            using var stream = entry.Open();
            var manifest = JsonSerializer.Deserialize<BackupManifest>(stream, JsonDefaults.DataFile);
            if (manifest is null || !string.Equals(manifest.Kind, BackupManifest.ExpectedKind, StringComparison.Ordinal))
                return null;
            manifest.Files ??= [];
            manifest.Files.RemoveAll(f => f is null);
            return manifest;
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// The action log up to its last line break: a line being appended while the backup reads it is
    /// left out rather than stored half-written.
    /// </summary>
    public static byte[] WholeLines(byte[] content)
    {
        var end = Array.LastIndexOf(content, (byte)'\n');
        return end == content.Length - 1 ? content : content[..(end + 1)];
    }

    /// <summary>Reads a file another part of the app may be writing (the action log appends).</summary>
    private static byte[] ReadShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover .partial is never listed, restored or pruned.
        }
    }
}

/// <summary>
/// Runs backups for the app (D18-4): one at a time, to the folder in the settings, pruning to the number
/// to keep. Automatic backups (daily, before Apply) do nothing until a folder is chosen.
/// </summary>
public sealed class BackupService
{
    private readonly string _dataDirectory;
    private readonly Func<BackupSettings> _settings;
    private readonly string _appVersion;
    private readonly Func<DateTimeOffset> _now;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _lastFolder;

    public BackupService(string dataDirectory, Func<BackupSettings> settings, string appVersion, Func<DateTimeOffset>? now = null)
    {
        _dataDirectory = dataDirectory;
        _settings = settings;
        _appVersion = appVersion;
        _now = now ?? (() => DateTimeOffset.Now);
    }

    public string DataDirectory => _dataDirectory;

    /// <summary>
    /// When the newest backup in the folder was made, cached: read from the folder once, then kept up to
    /// date by each backup made here. Null before any.
    /// </summary>
    public DateTimeOffset? LastBackup { get; private set; }

    /// <summary>Raised after a backup is made (on the thread that made it).</summary>
    public event EventHandler<BackupInfo>? BackedUp;

    /// <summary>Backs up now and prunes. Throws <see cref="BackupException"/> with a message for the user.</summary>
    public async Task<BackupInfo> BackUpAsync(string reason)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var settings = _settings();
            var folder = settings.Folder;
            var keep = settings.KeepCount;
            var backup = await Task.Run(() =>
            {
                var made = DataBackup.Create(_dataDirectory, folder, _appVersion, reason, _now());
                DataBackup.Prune(folder, keep);
                return made;
            }).ConfigureAwait(false);
            // The backup just made is the newest in its folder: no need to read the folder again.
            _lastFolder = folder;
            LastBackup = backup.Created;
            BackedUp?.Invoke(this, backup);
            return backup;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// The newest backup's time in the chosen folder. Read from the folder once per folder (opening every
    /// zip would download Google Drive placeholders); after that each backup made here keeps it up to date.
    /// </summary>
    public async Task<DateTimeOffset?> LastBackupAsync()
    {
        var folder = _settings().Folder;
        if (string.IsNullOrWhiteSpace(folder))
            return null;
        if (!string.Equals(_lastFolder, folder, StringComparison.OrdinalIgnoreCase))
        {
            var last = await Task.Run(() => DataBackup.LastBackupTime(folder)).ConfigureAwait(false);
            _lastFolder = folder;
            LastBackup = last;
        }
        return LastBackup;
    }

    /// <summary>
    /// The daily backup, if a folder is chosen, daily backups are on and the newest backup is a day old.
    /// Returns null when nothing was due; throws <see cref="BackupException"/> when one was due and failed.
    /// </summary>
    public async Task<BackupInfo?> BackUpIfDailyDueAsync()
    {
        var settings = _settings();
        if (string.IsNullOrWhiteSpace(settings.Folder) || !settings.Daily)
            return null;
        await LastBackupAsync().ConfigureAwait(false);
        if (!DataBackup.IsDailyDue(LastBackup, _now()))
            return null;
        return await BackUpAsync(BackupReasons.Daily).ConfigureAwait(false);
    }

    /// <summary>
    /// The backup before an Apply (user decision for D18-4: a backup that fails or is slow never blocks
    /// Apply). Returns null when it was made, or isn't wanted; otherwise a warning to show. Waits at most
    /// <paramref name="wait"/>: past that, Apply goes ahead and the backup finishes on its own.
    /// </summary>
    public async Task<string?> BackUpBeforeApplyAsync(TimeSpan wait)
    {
        try
        {
            var settings = _settings();
            if (string.IsNullOrWhiteSpace(settings.Folder) || !settings.BeforeApply)
                return null;
            var backup = BackUpAsync(BackupReasons.BeforeApply);
            var finished = await Task.WhenAny(backup, Task.Delay(wait)).ConfigureAwait(false);
            if (finished != backup)
            {
                _ = backup.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                return "The backup before Apply is taking a while, so Apply went ahead. The backup finishes on its own.";
            }
            await backup.ConfigureAwait(false);
            return null;
        }
        catch (BackupException ex)
        {
            return $"No backup was made before this Apply. {ex.Message}";
        }
        catch (Exception ex)
        {
            // Anything else too: a backup never blocks Apply.
            return $"No backup was made before this Apply: {ex.Message}";
        }
    }

    /// <summary>Restores a backup (see <see cref="DataBackup.Restore"/>), never while another backup runs.</summary>
    public async Task<RestoreResult> RestoreAsync(string backupPath, IReadOnlyCollection<string>? only = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var folder = _settings().Folder;
            var result = await Task.Run(() => DataBackup.Restore(backupPath, _dataDirectory, folder, _appVersion, _now(), only)).ConfigureAwait(false);
            _lastFolder = folder;
            LastBackup = result.SafetyBackup.Created;
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
