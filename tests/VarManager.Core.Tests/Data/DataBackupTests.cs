using System.IO.Compression;
using System.Text.Json.Nodes;
using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

/// <summary>D18-4: backing up your own data to a folder you pick, and restoring it.</summary>
public class DataBackupTests : IDisposable
{
    /// <summary>Never reached: a busy machine must not turn a backup test into a "taking a while" one.</summary>
    private static readonly TimeSpan LongEnough = TimeSpan.FromMinutes(5);

    private static readonly DateTimeOffset When = new(2026, 12, 10, 14, 30, 5, TimeSpan.FromHours(1));
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string DataFolder(string name = "VarManagerData")
    {
        var folder = _temp.Combine(name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private string Target(string name = "Google Drive")
    {
        var folder = _temp.Combine(name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static void Write(string folder, string relative, string text)
    {
        var path = Path.Combine(folder, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void A_backup_holds_the_data_files_and_job_files_with_a_manifest_and_leaves_out_the_rest()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"schemaVersion\": 2 }");
        Write(data, "settings.json", "{ \"schemaVersion\": 1 }");
        Write(data, "actions.jsonl", "{\"a\":1}\n");
        Write(data, "pending.json", "{ }");
        Write(data, "studiohistory.json", "{ }");
        Write(data, "cleanupchoices.json", "{ }");
        Write(data, "index.json", "{ }");
        Write(data, "assethashes.json", "{ }");
        Write(data, "user.json.bak", "{ }");
        Write(data, "thumbs/a.jpg", "x");
        Write(data, "TextureStaging/studio/jobs/body-swap_ab12.json", "{ \"type\": \"x\" }");
        Write(data, "TextureStaging/studio/body-swap/out.png", "png");
        // T9-2b: the painted masks are the user's work.
        Write(data, "CleanupMasks/fix_0123456789abcdef.png", "png");
        Write(data, "CleanupMasks/notes.txt", "x");

        var backup = DataBackup.Create(data, Target(), "1.0.0", BackupReasons.Manual, When);

        Assert.Equal($"VarManager backup {When.ToLocalTime():yyyy-MM-dd HHmmss}.zip", Path.GetFileName(backup.Path));
        Assert.Equal(
            ["CleanupMasks/fix_0123456789abcdef.png", "TextureStaging/studio/jobs/body-swap_ab12.json", "actions.jsonl", "cleanupchoices.json", "pending.json", "settings.json", "studiohistory.json", "user.json"],
            backup.Manifest.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        var user = backup.Manifest.Files.Single(f => f.Path == "user.json");
        Assert.Equal(new FileInfo(Path.Combine(data, "user.json")).Length, user.Size);
        Assert.Equal(FileHash.Sha256(Path.Combine(data, "user.json")), user.Sha256);

        var read = DataBackup.ReadManifest(backup.Path);
        Assert.NotNull(read);
        Assert.Equal("1.0.0", read.AppVersion);
        Assert.Equal(When, read.Created);
        Assert.Equal(BackupReasons.Manual, read.Reason);
        Assert.Equal(8, read.Files.Count);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(backup.Path)!, "*.partial"));
    }

    [Fact]
    public void A_missing_target_folder_gives_a_clear_error_and_writes_nothing()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var missing = _temp.Combine("G", "My Drive", "Var Manager");

        var error = Assert.Throws<BackupException>(() => DataBackup.Create(data, missing, "1.0.0", BackupReasons.Manual, When));

        Assert.Contains("can't be found", error.Message);
        Assert.Contains(missing, error.Message);
        Assert.False(Directory.Exists(missing));
        Assert.Contains("No backup folder", Assert.Throws<BackupException>(() => DataBackup.CheckFolder(null)).Message);
    }

    [Fact]
    public void Backups_made_in_the_same_second_get_their_own_names()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var target = Target();

        var first = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        var second = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);

        Assert.NotEqual(first.Path, second.Path);
        Assert.EndsWith(" (2).zip", second.Path);
        Assert.Equal(2, DataBackup.List(target).Count);
    }

    [Fact]
    public void The_list_shows_only_complete_backups_Var_Manager_made_newest_first()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var target = Target();
        var older = DataBackup.Create(data, target, "0.9.9", BackupReasons.Daily, When.AddDays(-1));
        var newer = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        // A half-written backup, someone else's zip with the same name pattern, and unrelated files.
        File.WriteAllText(Path.Combine(target, "VarManager backup 2026-12-11 000000.zip.partial"), "half");
        using (var zip = ZipFile.Open(Path.Combine(target, "VarManager backup 2026-12-12 000000.zip"), ZipArchiveMode.Create))
            zip.CreateEntry("manifest.json").Open().Dispose();
        File.WriteAllText(Path.Combine(target, "VarManager backup broken.zip"), "not a zip");
        File.WriteAllText(Path.Combine(target, "holiday.jpg"), "x");

        var list = DataBackup.List(target);

        Assert.Equal([newer.Path, older.Path], list.Select(b => b.Path));
        Assert.Equal(When, DataBackup.LastBackupTime(target));
        Assert.Empty(DataBackup.List(_temp.Combine("nowhere")));
    }

    [Fact]
    public void Pruning_keeps_the_newest_and_only_deletes_backups_Var_Manager_made()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var target = Target();
        var made = Enumerable.Range(0, 5).Select(i => DataBackup.Create(data, target, "1.0.0", BackupReasons.Daily, When.AddDays(i))).ToList();
        var foreign = Path.Combine(target, "VarManager backup 2020-01-01 000000.zip");
        using (var zip = ZipFile.Open(foreign, ZipArchiveMode.Create))
            zip.CreateEntry("readme.txt").Open().Dispose();
        var other = Path.Combine(target, "notes.txt");
        File.WriteAllText(other, "mine");
        var sub = Path.Combine(target, "old");
        Directory.CreateDirectory(sub);
        File.Copy(made[0].Path, Path.Combine(sub, Path.GetFileName(made[0].Path)));

        var deleted = DataBackup.Prune(target, 2);

        Assert.Equal(made.Take(3).Select(b => b.Path).Order(), deleted.Order());
        Assert.Equal([made[4].Path, made[3].Path], DataBackup.List(target).Select(b => b.Path));
        Assert.True(File.Exists(foreign));
        Assert.True(File.Exists(other));
        Assert.True(File.Exists(Path.Combine(sub, Path.GetFileName(made[0].Path))));
    }

    private static void FakeBackup(string path, string? kind, DateTimeOffset created)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        var manifest = new JsonObject { ["schemaVersion"] = 1, ["appVersion"] = "1.0.0", ["created"] = created.ToString("O"), ["reason"] = "daily", ["files"] = new JsonArray() };
        if (kind is not null)
            manifest["kind"] = kind;
        using var writer = new StreamWriter(zip.CreateEntry("manifest.json").Open());
        writer.Write(manifest.ToJsonString());
    }

    [Fact]
    public void A_manifest_without_the_expected_kind_is_never_listed_or_pruned()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var target = Target();
        var noKind = Path.Combine(target, "VarManager backup 2020-01-01 000000.zip");
        var otherKind = Path.Combine(target, "VarManager backup 2020-01-02 000000.zip");
        FakeBackup(noKind, null, When.AddYears(-6));
        FakeBackup(otherKind, "some-other-tool", When.AddYears(-6));
        Assert.Equal("", new BackupManifest().Kind);
        for (var i = 0; i < 3; i++)
            DataBackup.Create(data, target, "1.0.0", BackupReasons.BeforeApply, When.AddMinutes(i));

        Assert.Equal(3, DataBackup.List(target).Count);
        DataBackup.Prune(target, 1);

        Assert.True(File.Exists(noKind));
        Assert.True(File.Exists(otherKind));
        Assert.Null(DataBackup.ReadManifest(noKind));
        Assert.Null(DataBackup.ReadManifest(otherKind));
        Assert.Single(DataBackup.List(target));
    }

    [Fact]
    public void Pruning_always_keeps_the_newest_daily_and_manual_backups()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var target = Target();
        var daily = DataBackup.Create(data, target, "1.0.0", BackupReasons.Daily, When);
        var manual = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When.AddMinutes(1));
        var olderDaily = DataBackup.Create(data, target, "1.0.0", BackupReasons.Daily, When.AddDays(-1));
        var applies = Enumerable.Range(0, 5).Select(i => DataBackup.Create(data, target, "1.0.0", BackupReasons.BeforeApply, When.AddHours(1 + i))).ToList();

        var deleted = DataBackup.Prune(target, 2);

        Assert.Equal(
            new[] { applies[4].Path, applies[3].Path, manual.Path, daily.Path },
            DataBackup.List(target).Select(b => b.Path));
        Assert.Contains(olderDaily.Path, deleted);
    }

    [Fact]
    public void A_half_appended_action_log_line_is_left_out()
    {
        var data = DataFolder();
        Write(data, "actions.jsonl", "{\"a\":1}\n{\"b\":2}\n{\"c\":");
        var backup = DataBackup.Create(data, Target(), "1.0.0", BackupReasons.Manual, When);

        using var zip = ZipFile.OpenRead(backup.Path);
        using var reader = new StreamReader(zip.GetEntry("actions.jsonl")!.Open());
        Assert.Equal("{\"a\":1}\n{\"b\":2}\n", reader.ReadToEnd());
        Assert.Equal(16, backup.Manifest.Files.Single().Size);
        Assert.Empty(DataBackup.WholeLines("{\"c\":"u8.ToArray()));
    }

    [Fact]
    public void A_file_changed_in_the_backup_with_the_same_size_restores_nothing()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"v\": \"old\" }");
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        using (var zip = ZipFile.Open(backup.Path, ZipArchiveMode.Update))
        {
            zip.GetEntry("user.json")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("user.json").Open());
            writer.Write("{ \"v\": \"bad\" }");
        }
        Write(data, "user.json", "{ \"v\": \"new\" }");

        var error = Assert.Throws<BackupException>(() => DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1)));

        Assert.Contains("damaged", error.Message);
        Assert.Contains("new", File.ReadAllText(Path.Combine(data, "user.json")));
    }

    [Fact]
    public void The_cleanup_choices_are_backed_up_and_restored()
    {
        var data = DataFolder();
        var path = Path.Combine(data, CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.SetDisabled("look:Kestrel.Hana", "face", ["face-d0001", "face-d0003"]);
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        Assert.Contains(backup.Manifest.Files, f => f.Path == CleanupChoicesStore.FileName);

        // Choices changed since: the restore brings back the backed-up ones.
        store.SetDisabled("look:Kestrel.Hana", "face", []);
        var result = DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1));

        Assert.Contains(CleanupChoicesStore.FileName, result.Restored);
        var restored = new CleanupChoicesStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, restored.Load().Status);
        Assert.Equal(["face-d0001", "face-d0003"], restored.Disabled("look:Kestrel.Hana", "face"));
    }

    [Fact]
    public void Restore_backs_up_the_current_data_first_then_writes_each_file_atomically_keeping_bak()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"schemaVersion\": 2, \"was\": \"backed up\" }");
        Write(data, "TextureStaging/studio/jobs/a.json", "{ \"job\": 1 }");
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        Write(data, "user.json", "{ \"schemaVersion\": 2, \"was\": \"changed since\" }");
        File.Delete(Path.Combine(data, "TextureStaging/studio/jobs/a.json"));
        Write(data, "TextureStaging/studio/jobs/b.json", "{ \"job\": 2 }");

        var result = DataBackup.Restore(backup.Path, data, target, "1.0.1", When.AddHours(1));

        Assert.Contains("backed up", File.ReadAllText(Path.Combine(data, "user.json")));
        Assert.Contains("changed since", File.ReadAllText(Path.Combine(data, "user.json.bak")));
        Assert.Equal("{ \"job\": 1 }", File.ReadAllText(Path.Combine(data, "TextureStaging/studio/jobs/a.json")));
        // Restore only writes: a job saved since is left alone.
        Assert.True(File.Exists(Path.Combine(data, "TextureStaging/studio/jobs/b.json")));
        Assert.Equal(["TextureStaging/studio/jobs/a.json", "user.json"], result.Restored.Order(StringComparer.Ordinal));
        Assert.Equal(BackupReasons.BeforeRestore, result.SafetyBackup.Manifest.Reason);
        using var safety = ZipFile.OpenRead(result.SafetyBackup.Path);
        using var reader = new StreamReader(safety.GetEntry("user.json")!.Open());
        Assert.Contains("changed since", reader.ReadToEnd());
        Assert.Empty(Directory.GetFiles(data, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Restore_can_be_limited_to_chosen_files()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"v\": \"old\" }");
        Write(data, "pending.json", "{ \"v\": \"old\" }");
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        Write(data, "user.json", "{ \"v\": \"new\" }");
        Write(data, "pending.json", "{ \"v\": \"new\" }");

        DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1), ["user.json"]);

        Assert.Contains("old", File.ReadAllText(Path.Combine(data, "user.json")));
        Assert.Contains("new", File.ReadAllText(Path.Combine(data, "pending.json")));
    }

    [Fact]
    public void Restore_does_nothing_when_the_current_data_cant_be_backed_up_first()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"v\": \"old\" }");
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        Write(data, "user.json", "{ \"v\": \"new\" }");

        Assert.Throws<BackupException>(() => DataBackup.Restore(backup.Path, data, _temp.Combine("unplugged"), "1.0.0", When));

        Assert.Contains("new", File.ReadAllText(Path.Combine(data, "user.json")));
    }

    [Fact]
    public void A_damaged_backup_restores_nothing()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"v\": \"old\" }");
        Write(data, "pending.json", "{ \"v\": \"old\" }");
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        using (var zip = ZipFile.Open(backup.Path, ZipArchiveMode.Update))
        {
            zip.GetEntry("user.json")!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("user.json").Open());
            writer.Write("{ \"v\": \"tampered\" }");
        }
        Write(data, "user.json", "{ \"v\": \"new\" }");
        Write(data, "pending.json", "{ \"v\": \"new\" }");

        var error = Assert.Throws<BackupException>(() => DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1)));

        Assert.Contains("damaged", error.Message);
        Assert.Contains("new", File.ReadAllText(Path.Combine(data, "user.json")));
        Assert.Contains("new", File.ReadAllText(Path.Combine(data, "pending.json")));
    }

    [Fact]
    public void Package_projects_join_the_backup_and_restore()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ \"schemaVersion\": 2 }");
        var store = new VarManager.Core.Builder.PackageProjectStore(data);
        var project = VarManager.Core.Builder.PackageProject.New(When);
        project.Creator = "Wren";
        project.PackageName = "Beach";
        project.Folders.Add("Saves/scene/Wren");
        store.Save(project, When);
        store.Save(project, When); // leaves a .bak, which isn't backed up
        Write(data, "PackageProjects/readme.txt", "x");

        var backup = DataBackup.Create(data, Target(), "1.0.0", BackupReasons.Manual, When);

        Assert.Equal([$"PackageProjects/{project.Id}.json", "user.json"], backup.Manifest.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.True(DataBackup.IsBackupPath($"PackageProjects/{project.Id}.json"));
        Assert.False(DataBackup.IsBackupPath("PackageProjects/sub/x.json"));
        Assert.False(DataBackup.IsBackupPath("PackageProjects/../user.json"));

        File.Delete(store.PathOf(project.Id));
        File.Delete(store.PathOf(project.Id) + ".bak");
        DataBackup.Restore(backup.Path, data, Target(), "1.0.0", When.AddMinutes(1));

        var restored = Assert.Single(store.LoadAll().Projects);
        Assert.Equal("Wren", restored.Creator);
        Assert.Equal(["Saves/scene/Wren"], restored.Folders);
    }

    [Fact]
    public void A_manifest_naming_a_file_outside_the_data_files_is_refused()
    {
        Assert.True(DataBackup.IsBackupPath("user.json"));
        Assert.True(DataBackup.IsBackupPath("TextureStaging/studio/jobs/x.json"));
        Assert.False(DataBackup.IsBackupPath("index.json"));
        Assert.False(DataBackup.IsBackupPath("../user.json"));
        Assert.False(DataBackup.IsBackupPath("TextureStaging/studio/jobs/../../../evil.json"));
        Assert.False(DataBackup.IsBackupPath("TextureStaging/studio/jobs/sub/x.json"));
        Assert.False(DataBackup.IsBackupPath("TextureStaging/studio/jobs/x.png"));
        Assert.True(DataBackup.IsBackupPath("CleanupMasks/fix_0123456789abcdef.png"));
        Assert.False(DataBackup.IsBackupPath("CleanupMasks/../user.png"));
        Assert.False(DataBackup.IsBackupPath("CleanupMasks/sub/x.png"));
        Assert.False(DataBackup.IsBackupPath("CleanupMasks/x.json"));
    }

    [Fact]
    public void A_restored_settings_file_keeps_the_current_backup_settings()
    {
        var data = DataFolder();
        var store = new SettingsStore(data);
        store.Save(new AppSettings { Folders = { VamRoot = @"C:\Old VaM" } });
        var target = Target();
        var backup = DataBackup.Create(data, target, "1.0.0", BackupReasons.Manual, When);
        store.Save(new AppSettings { Folders = { VamRoot = @"C:\New VaM" }, Backup = { Folder = target, KeepCount = 4 } });

        DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1));

        var loaded = store.Load();
        Assert.Equal(DataFileLoadStatus.Loaded, loaded.Status);
        Assert.Equal(@"C:\Old VaM", loaded.Value.Folders.VamRoot);
        Assert.Equal(target, loaded.Value.Backup.Folder);
        Assert.Equal(4, loaded.Value.Backup.KeepCount);
    }

    [Fact]
    public void Settings_from_before_backups_keep_them_off()
    {
        var data = DataFolder();
        Write(data, "settings.json", "{ \"schemaVersion\": 1, \"folders\": { \"vamRoot\": \"C:\\\\VaM\" } }");

        var loaded = new SettingsStore(data).Load().Value;

        Assert.Null(loaded.Backup.Folder);
        Assert.Equal(BackupSettings.DefaultKeepCount, loaded.Backup.KeepCount);
    }

    public static TheoryData<string> SavedVersions => new("0.9", "0.9.1", "0.9.2", "0.9.3", "0.9.4", "0.9.5", "0.9.6", "0.9.7", "0.9.8", "0.9.9");

    /// <summary>
    /// A backup of an older version's data restores, and the restored files load: the saved data folders
    /// under tests/Fixtures/Data stand in for a backup made by that version.
    /// </summary>
    [Theory]
    [MemberData(nameof(SavedVersions))]
    public void A_backup_from_an_older_version_restores_and_loads(string version)
    {
        var saved = Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", version);
        var old = DataFolder("old");
        foreach (var file in Directory.GetFiles(saved))
            File.Copy(file, Path.Combine(old, Path.GetFileName(file)));
        var target = Target();
        var backup = DataBackup.Create(old, target, version, BackupReasons.Daily, When);
        var data = DataFolder("new");
        Write(data, "user.json", "{ \"schemaVersion\": 1 }");

        var result = DataBackup.Restore(backup.Path, data, target, "1.0.0", When.AddHours(1));

        Assert.Contains("user.json", result.Restored);
        foreach (var relative in result.Restored)
            Assert.Equal(File.ReadAllBytes(Path.Combine(saved, relative)), File.ReadAllBytes(Path.Combine(data, relative)));
        Assert.DoesNotContain("index.json", result.Restored);

        Assert.Equal(DataFileLoadStatus.Loaded, new SettingsStore(data).Load().Status);
        var user = new UserStore(data);
        Assert.Contains(user.Load().Status, new[] { DataFileLoadStatus.Loaded, DataFileLoadStatus.Migrated });
        var queue = new PendingQueue(data, null!, new NoVam(), () => new QueueLocations(null, null, null));
        Assert.Contains(queue.LoadStatus, new[] { DataFileLoadStatus.Loaded, DataFileLoadStatus.Migrated });
        Assert.NotEmpty(queue.Entries);
        var log = new ActionLog(data).ReadAll();
        Assert.Equal(0, log.UnreadableLines);
        Assert.NotEmpty(log.Entries);
        if (File.Exists(Path.Combine(saved, StudioHistory.FileName)))
        {
            var history = new StudioHistory(Path.Combine(data, StudioHistory.FileName));
            Assert.Equal(DataFileLoadStatus.Loaded, history.Load().Status);
            Assert.NotEmpty(history.Runs);
        }
    }

    [Fact]
    public async Task The_daily_backup_runs_once_a_day_and_not_without_a_folder()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var settings = new BackupSettings();
        var now = When;
        var service = new BackupService(data, () => settings, "1.0.0", () => now);

        Assert.Null(await service.BackUpIfDailyDueAsync());
        Assert.Null(await service.BackUpBeforeApplyAsync(LongEnough));

        settings.Folder = Target();
        Assert.NotNull(await service.BackUpIfDailyDueAsync());
        now = When.AddHours(23);
        Assert.Null(await service.BackUpIfDailyDueAsync());
        now = When.AddHours(24);
        var second = await service.BackUpIfDailyDueAsync();
        Assert.NotNull(second);
        Assert.Equal(BackupReasons.Daily, second.Manifest.Reason);

        // A new run of the app finds the last backup in the folder.
        var restarted = new BackupService(data, () => settings, "1.0.0", () => now.AddHours(1));
        Assert.Null(await restarted.BackUpIfDailyDueAsync());
        settings.Daily = false;
        Assert.Null(await new BackupService(data, () => settings, "1.0.0", () => now.AddDays(5)).BackUpIfDailyDueAsync());
    }

    [Fact]
    public async Task The_last_backup_time_is_read_from_the_folder_once()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var settings = new BackupSettings { Folder = Target() };
        var made = DataBackup.Create(data, settings.Folder, "1.0.0", BackupReasons.Daily, When);
        var now = When.AddHours(1);
        var service = new BackupService(data, () => settings, "1.0.0", () => now);

        Assert.Equal(When, await service.LastBackupAsync());
        Assert.Null(await service.BackUpIfDailyDueAsync());
        // Gone from the folder: the cached time stands, so the folder isn't opened on every check.
        File.Delete(made.Path);
        now = When.AddHours(2);
        Assert.Null(await service.BackUpIfDailyDueAsync());
        Assert.Equal(When, service.LastBackup);
    }

    [Fact]
    public async Task Any_failure_of_the_backup_before_Apply_becomes_a_warning()
    {
        var data = DataFolder();
        var service = new BackupService(data, () => throw new InvalidOperationException("broken settings"), "1.0.0", () => When);

        var warning = await service.BackUpBeforeApplyAsync(LongEnough);

        Assert.NotNull(warning);
        Assert.Contains("broken settings", warning);
    }

    [Fact]
    public async Task The_backup_before_Apply_warns_instead_of_blocking_when_the_folder_is_missing()
    {
        var data = DataFolder();
        Write(data, "pending.json", "{ }");
        var settings = new BackupSettings { Folder = _temp.Combine("unplugged") };
        var service = new BackupService(data, () => settings, "1.0.0", () => When);

        var warning = await service.BackUpBeforeApplyAsync(LongEnough);

        Assert.NotNull(warning);
        Assert.Contains("can't be found", warning);

        settings.Folder = Target();
        Assert.Null(await service.BackUpBeforeApplyAsync(LongEnough));
        Assert.Equal(BackupReasons.BeforeApply, Assert.Single(DataBackup.List(settings.Folder)).Manifest.Reason);
        settings.BeforeApply = false;
        Assert.Null(await service.BackUpBeforeApplyAsync(LongEnough));
        Assert.Single(DataBackup.List(settings.Folder));
    }

    [Fact]
    public async Task Backups_through_the_service_are_pruned_to_the_number_to_keep()
    {
        var data = DataFolder();
        Write(data, "user.json", "{ }");
        var settings = new BackupSettings { Folder = Target(), KeepCount = 3 };
        var now = When;
        var service = new BackupService(data, () => settings, "1.0.0", () => now);

        for (var i = 0; i < 5; i++)
        {
            now = When.AddMinutes(i);
            await service.BackUpAsync(BackupReasons.Manual);
        }

        Assert.Equal(3, DataBackup.List(settings.Folder).Count);
        Assert.Equal(When.AddMinutes(4), service.LastBackup);
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (VarManager.slnx) not found.");
    }
}
