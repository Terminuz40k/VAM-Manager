using System.Reflection;

namespace VarManager.Core.Data;

/// <summary>The app's version, from Directory.Build.props (R0-9).</summary>
public static class AppVersion
{
    /// <summary>"0.9.0": major.minor.patch of the running build.</summary>
    public static string Current { get; } = FromAssembly(typeof(AppVersion).Assembly);

    /// <summary>"0.9", or "0.9.1" when there is a patch number: for the title bar.</summary>
    public static string Display => Short(Current);

    public static string Short(string version)
    {
        var parts = version.Split('.');
        return parts.Length >= 3 && parts[2] != "0" ? string.Join('.', parts.Take(3)) : string.Join('.', parts.Take(2));
    }

    private static string FromAssembly(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrEmpty(informational))
            return informational.Split('+')[0];
        var version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}

/// <summary>Contents of version.json: the app version that last used this data folder.</summary>
public sealed class DataFolderVersion : IVersionedData
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "version.json";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string AppVersion { get; set; } = "";
}

/// <summary>
/// Before a different version of the app uses an existing VarManagerData folder, copy the files that
/// can't be rebuilt from the disk (R0-9): settings, your tags and marks, the pending queue, the
/// action log, the Package Builder's projects, the Cleanup tab's choices and painted masks and the Skin Builder's tray, preset in progress and slider profiles. They go to VarManagerData\backups\&lt;date&gt; &lt;old&gt; to &lt;new&gt;\ and are never deleted
/// by the app. The index, thumbnails and caches are left out: a Refresh rebuilds them.
/// </summary>
public static class UpgradeBackup
{
    public const string FolderName = "backups";

    /// <summary>The files worth keeping, with their .bak copies.</summary>
    public static readonly string[] Files =
    [
        "settings.json", "user.json", "pending.json", "actions.jsonl", "owncontent.json",
        // The Cleanup tab's choices (T9-2): what the user unticked can't be rebuilt.
        TextureSets.CleanupChoicesStore.FileName,
        // The Skin Builder's tray (T13-2): which maps the user gathered and the kinds they set can't be rebuilt.
        SkinBuilder.SkinTrayStore.FileName,
        // The skin preset being built (T13-3): the maps, character and settings the user chose.
        SkinBuilder.SkinGridStore.FileName,
        // The user's slider profiles and the sets they are attached to (T13-4).
        SkinBuilder.SkinProfileStore.FileName,
    ];

    /// <summary>
    /// Folders whose files (one pattern, top level only) are copied into the same sub-folder of the backup:
    /// the Package Builder's projects with their .bak copies (D17-2) and the Cleanup tab's painted masks (T9-2b).
    /// </summary>
    public static readonly (string Folder, string Pattern)[] Folders =
    [
        (Builder.PackageProjectStore.FolderName, "*.json*"),
        (TextureSets.CleanupChoicesStore.MasksFolderName, "*.png"),
    ];

    /// <summary>
    /// Backs the data folder up if it was last used by another version (or by one from before
    /// version numbers), then records <paramref name="currentVersion"/>. Returns the backup folder,
    /// or null when nothing needed backing up: a new data folder, or the same version as last time.
    /// </summary>
    public static string? Run(string dataDirectory, string currentVersion, DateTimeOffset? now = null)
    {
        var versionPath = Path.Combine(dataDirectory, DataFolderVersion.FileName);
        var last = File.Exists(versionPath)
            ? DataFile.Load(versionPath, () => new DataFolderVersion(), DataFolderVersion.CurrentSchemaVersion).Value.AppVersion
            : null;
        if (string.Equals(last, currentVersion, StringComparison.OrdinalIgnoreCase))
            return null;

        string? backup = null;
        var existing = Files.SelectMany(f => new[] { f, f + DataFile.BackupSuffix })
            .Where(f => File.Exists(Path.Combine(dataDirectory, f)))
            .ToList();
        foreach (var (folder, pattern) in Folders)
        {
            var path = Path.Combine(dataDirectory, folder);
            if (Directory.Exists(path))
                existing.AddRange(Directory.GetFiles(path, pattern, SearchOption.TopDirectoryOnly).Select(f => Path.Combine(folder, Path.GetFileName(f))));
        }
        if (existing.Count > 0)
        {
            var from = string.IsNullOrEmpty(last) ? "before 0.9" : last;
            var name = $"{(now ?? DateTimeOffset.Now):yyyy-MM-dd HHmm} {from} to {currentVersion}";
            backup = Path.Combine(dataDirectory, FolderName, name);
            for (var n = 2; Directory.Exists(backup); n++)
                backup = Path.Combine(dataDirectory, FolderName, $"{name} ({n})");
            Directory.CreateDirectory(backup);
            foreach (var file in existing)
            {
                var target = Path.Combine(backup, file);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(dataDirectory, file), target);
            }
        }

        Directory.CreateDirectory(dataDirectory);
        DataFile.Save(versionPath, new DataFolderVersion { AppVersion = currentVersion });
        return backup;
    }
}
