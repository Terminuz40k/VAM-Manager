using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

/// <summary>R1-8: data files exactly as version 0.9.1 wrote them, kept in tests/Fixtures/Data/0.9.1.</summary>
public sealed class Compatibility091Tests() : CompatibilitySince091Tests("0.9.1");

/// <summary>R1-10: data files exactly as version 0.9.2 wrote them, kept in tests/Fixtures/Data/0.9.2.</summary>
public sealed class Compatibility092Tests() : CompatibilitySince091Tests("0.9.2");

/// <summary>R1-12: data files exactly as version 0.9.3 wrote them, kept in tests/Fixtures/Data/0.9.3.</summary>
public sealed class Compatibility093Tests() : CompatibilitySince091Tests("0.9.3");

/// <summary>
/// R1-16: data files exactly as version 0.9.4 wrote them, kept in tests/Fixtures/Data/0.9.4. Adds
/// what 0.9.4 added: the Keep folder and its list switch (R1-13), Keep and Move back entries (R1-14)
/// and a hidden look (R1-15).
/// </summary>
public sealed class Compatibility094Tests() : CompatibilitySince094Tests("0.9.4");

/// <summary>R1-18: data files exactly as version 0.9.5 wrote them, kept in tests/Fixtures/Data/0.9.5.</summary>
public sealed class Compatibility095Tests() : CompatibilitySince094Tests("0.9.5");

/// <summary>R1-19: data files exactly as version 0.9.6 wrote them, kept in tests/Fixtures/Data/0.9.6.</summary>
public sealed class Compatibility096Tests() : CompatibilitySince096Tests("0.9.6");

/// <summary>R1-20: data files exactly as version 0.9.7 wrote them, kept in tests/Fixtures/Data/0.9.7.</summary>
public sealed class Compatibility097Tests() : CompatibilitySince097Tests("0.9.7");

/// <summary>R1-22: data files exactly as version 0.9.8 wrote them, kept in tests/Fixtures/Data/0.9.8.</summary>
public sealed class Compatibility098Tests() : CompatibilitySince098Tests("0.9.8");

/// <summary>R1-23: data files exactly as version 0.9.9 wrote them, kept in tests/Fixtures/Data/0.9.9.</summary>
public sealed class Compatibility099Tests() : CompatibilitySince099Tests("0.9.9");

/// <summary>
/// The saved data of a version from 0.9.9 on: the 0.9.8 checks plus the Texture Studio job history
/// (T9-4) and used-by including stored packages (D18-6).
/// </summary>
public abstract class CompatibilitySince099Tests(string version) : CompatibilitySince098Tests(version)
{
    private static readonly DateTimeOffset RunStarted = new(2026, 12, 9, 22, 15, 0, TimeSpan.FromHours(1));

    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Ui.List("library").UsedByIncludesStored = true;
    }

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var path = Path.Combine(folder, StudioHistory.FileName);
        if (File.Exists(path))
            File.Delete(path);
        var history = new StudioHistory(path);
        history.Load();
        history.Record(new StudioRun
        {
            Id = "run-0001", Tab = "cleanup", Subject = "Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana",
            SubjectLabel = "Hana", Job = "{\"type\":\"tone-match\",\"seed\":7}", JobType = "tone-match",
            Started = RunStarted, Finished = RunStarted.AddSeconds(42), Result = StudioRunResults.Done,
            OutputFolder = @"C:\VarManagerData\staging\run-0001",
            Outputs = [@"C:\VarManagerData\staging\run-0001\Hana_D.3f9a.png"],
        });
        history.Record(new StudioRun
        {
            Id = "run-0002", Tab = "convert", Subject = @"folder:D:\DAZ\Skins\V4", SubjectLabel = "V4",
            Job = "{\"type\":\"convert\"}", JobType = "convert",
            Started = RunStarted.AddMinutes(5), Finished = RunStarted.AddMinutes(6), Result = StudioRunResults.Failed,
            Message = "The source folder has no diffuse map.", OutputFolder = @"C:\VarManagerData\staging\run-0002",
        });
    }

    [Fact]
    public void Used_by_including_stored_packages_from_0_9_9_loads()
    {
        var result = new SettingsStore(CopySaved()).Load();
        Assert.True(result.Value.Ui.List("library").UsedByIncludesStored);
        Assert.False(result.Value.Ui.List("looks").UsedByIncludesStored);
    }

    [Fact]
    public void The_Texture_Studio_history_from_0_9_9_loads()
    {
        var history = new StudioHistory(Path.Combine(CopySaved(), StudioHistory.FileName));

        Assert.Equal(DataFileLoadStatus.Loaded, history.Load().Status);
        Assert.Equal(["run-0001", "run-0002"], history.Runs.Select(r => r.Id));
        var done = history.Runs[0];
        Assert.Equal("cleanup", done.Tab);
        Assert.Equal("tone-match", done.JobType);
        Assert.Equal("{\"type\":\"tone-match\",\"seed\":7}", done.Job);
        Assert.Equal(StudioRunResults.Done, done.Result);
        Assert.Equal(RunStarted, done.Started);
        Assert.Equal([@"C:\VarManagerData\staging\run-0001\Hana_D.3f9a.png"], done.Outputs);
        var failed = history.Runs[1];
        Assert.Equal(StudioRunResults.Failed, failed.Result);
        Assert.Equal("The source folder has no diffuse map.", failed.Message);
        Assert.Empty(failed.Outputs);
        Assert.Equal(["run-0002"], history.For(@"folder:d:\daz\skins\v4").Select(r => r.Id));
    }
}

/// <summary>The saved data of a version from 0.9.8 on: the 0.9.7 checks plus a sort type override (D16-1).</summary>
public abstract class CompatibilitySince098Tests(string version) : CompatibilitySince097Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        user.SetSortType(["Kestrel.Hana"], "Hair");
    }

    [Fact]
    public void The_sort_type_override_from_0_9_8_loads()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        Assert.Equal("Hair", user.SortType("Kestrel.Hana"));
        Assert.Null(user.SortType("Velvet.Noor"));
    }
}

/// <summary>The saved data of a version from 0.9.7 on: the 0.9.6 checks plus package notes (D16-2).</summary>
public abstract class CompatibilitySince097Tests(string version) : CompatibilitySince096Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        user.SetNote([("Kestrel.Hana", 1)], "skin normal map missing, otherwise fine");
        user.SetNote([("Velvet.Noor", 2)], "v2 lost its gloss map", versionOnly: true);
    }

    [Fact]
    public void The_package_notes_from_0_9_7_load()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        Assert.Equal("skin normal map missing, otherwise fine", user.Note("Kestrel.Hana", 1));
        Assert.Equal("skin normal map missing, otherwise fine", user.SharedNote("Kestrel.Hana"));
        Assert.Equal("v2 lost its gloss map", user.Note("Velvet.Noor", 2));
        Assert.True(user.HasVersionNote("Velvet.Noor", 2));
    }

    [Fact]
    public void Texture_set_favorites_start_empty_and_saving_one_keeps_the_rest()
    {
        var folder = CopySaved();
        var user = new UserStore(folder);
        user.Load();
        Assert.Empty(user.TextureSetFavorites());

        user.SetTextureSetFavorite(["Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"], true);

        var reloaded = new UserStore(folder);
        reloaded.Load();
        Assert.True(reloaded.IsTextureSetFavorite("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));
        Assert.Equal("v2 lost its gloss map", reloaded.Note("Velvet.Noor", 2));
        Assert.True(reloaded.IsHidden("Gale.Bob"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }
}

/// <summary>The saved data of a version from 0.9.6 on: the 0.9.4 checks plus the DAZ library folder (T2-2).</summary>
public abstract class CompatibilitySince096Tests(string version) : CompatibilitySince094Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Folders.DazLibrary = @"D:\DAZ Library";
    }

    [Fact]
    public void The_DAZ_library_folder_from_0_9_6_loads()
    {
        var settings = new SettingsStore(CopySaved()).Load().Value;
        Assert.Equal(@"D:\DAZ Library", settings.Folders.DazLibrary);
    }
}

/// <summary>The saved data of a version from 0.9.4 on: the 0.9.1 checks plus the Keep folder, Keep and Move back entries and hidden looks.</summary>
public abstract class CompatibilitySince094Tests(string version) : CompatibilitySince091Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        settings.Folders.KeepFolder = @"D:\VaM Keep";
        settings.Ui.List("looks").ShowKept = true;
        settings.Ui.List("looks").ShowHidden = true;
        user.SetHidden(["Gale.Bob"], true);
        entries.Add(new PendingEntry
        {
            Id = new Guid("11111111-0000-0000-0000-000000000004"), Action = "Keep", Title = "Keep Wren.Mia.1", StagedAt = When,
            Steps =
            [
                PendingStep.Copy(@"C:\VaM\AddonPackages\Looks\Wren.Mia.1.var", @"D:\VaM Archive\Wren\Wren.Mia.1.var"),
                PendingStep.Move(@"C:\VaM\AddonPackages\Looks\Wren.Mia.1.var", @"D:\VaM Keep\Looks\Wren.Mia.1.var"),
            ],
        });
        entries.Add(new PendingEntry
        {
            Id = new Guid("11111111-0000-0000-0000-000000000005"), Action = "MoveBack", Title = "Move Wren.Ada.1 back to AddonPackages", StagedAt = When,
            Group = "Move kept looks back to AddonPackages (1)",
            Steps = [PendingStep.Move(@"D:\VaM Keep\Wren.Ada.1.var", @"C:\VaM\AddonPackages\Wren.Ada.1.var")],
        });
    }

    [Fact]
    public void The_Keep_folder_and_hidden_looks_from_0_9_4_load()
    {
        var folder = CopySaved();
        var settings = new SettingsStore(folder).Load().Value;
        var user = new UserStore(folder);
        user.Load();

        Assert.Equal(@"D:\VaM Keep", settings.Folders.KeepFolder);
        Assert.True(settings.Ui.List("looks").ShowKept);
        Assert.True(settings.Ui.List("looks").ShowHidden);
        Assert.True(user.IsHidden("Gale.Bob"));
        Assert.False(user.IsHidden("Kestrel.Hana"));
    }

    [Fact]
    public void Keep_and_Move_back_changes_from_0_9_4_load()
    {
        var queue = new PendingQueue(CopySaved(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(["Disable", "Delete", "Extract", "Keep", "MoveBack"], queue.Entries.Select(e => e.Action));
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Move], queue.Entries[3].Steps.Select(s => s.Kind));
        Assert.Equal(@"D:\VaM Keep\Looks\Wren.Mia.1.var", queue.Entries[3].Steps[1].Destination);
        Assert.Equal("Move kept looks back to AddonPackages (1)", queue.Entries[4].Group);
    }
}

/// <summary>
/// The saved data of a version from 0.9.1 on. Covers what 0.9.1 added over 0.9: the To be deleted
/// folder (R1-3), Archive and Delete entries (R1-2, R1-3) and Extract steps (R1-6). Each version keeps
/// its own folder, written once with VM_WRITE_COMPAT_FIXTURES=&lt;version&gt;; never edit a saved folder.
/// </summary>
public abstract class CompatibilitySince091Tests(string version) : IDisposable
{
    private readonly string Version = version;
    protected static readonly DateTimeOffset When = new(2026, 12, 6, 21, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Saved => Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", Version);

    /// <summary>Adds what a later version stores, before the files are written; nothing for 0.9.1 to 0.9.3.</summary>
    protected virtual void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
    }

    /// <summary>Writes the data files a later version adds of its own into the saved folder; nothing before 0.9.9.</summary>
    protected virtual void ExtendFiles(string folder)
    {
    }

    protected string CopySaved() => Copy();

    private string Copy()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(Saved))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        return folder;
    }

    [Fact]
    public void Settings_from_0_9_1_load_with_the_To_be_deleted_folder()
    {
        var result = new SettingsStore(Copy()).Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Equal(@"C:\VaM", result.Value.Folders.VamRoot);
        Assert.Equal(@"D:\VaM Archive", result.Value.Folders.ArchiveRoot);
        Assert.Equal(@"D:\To be deleted", result.Value.Folders.ToBeDeletedFolder);
        Assert.Equal(["Archive", "Inbox"], result.Value.Ui.List("looks").HiddenLocations);
    }

    [Fact]
    public void Your_tags_and_archived_packages_from_0_9_1_load()
    {
        var user = new UserStore(Copy());

        Assert.Equal(DataFileLoadStatus.Loaded, user.Load().Status);
        Assert.Equal(["keep"], user.Tags("Kestrel.Hana"));
        Assert.Equal(@"D:\VaM Archive\Velvet\Velvet.Noor.2.var", user.Disabled("Velvet.Noor.2")!.ArchiveCopy);
    }

    [Fact]
    public void Texture_set_material_choices_start_empty_and_saving_one_keeps_the_rest()
    {
        // T6-3 adds textureSetMaterials to user.json; no released version wrote it.
        var folder = Copy();
        var user = new UserStore(folder);
        user.Load();
        Assert.Null(user.TextureSetMaterial("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));

        user.SetTextureSetMaterial("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap", "set");

        var reloaded = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Equal("set", reloaded.TextureSetMaterial("kestrel.hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public void Health_check_ignores_start_empty_and_saving_one_keeps_the_rest()
    {
        // D18-5 adds healthCheck to user.json; no released version wrote it.
        var folder = Copy();
        var user = new UserStore(folder);
        user.Load();
        Assert.Empty(user.HealthIgnored());
        Assert.Null(user.HealthLastRun());

        user.SetHealthIgnored(["old-version|Gale.Bob.1"], true);
        user.SetHealthLastRun(When);

        var reloaded = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Equal(["old-version|Gale.Bob.1"], reloaded.HealthIgnored());
        Assert.Equal(When, reloaded.HealthLastRun());
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public void Archive_Delete_and_Extract_changes_from_0_9_1_load()
    {
        var queue = new PendingQueue(Copy(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(DataFileLoadStatus.Loaded, queue.LoadStatus);
        Assert.Equal(["Disable", "Delete", "Extract"], queue.Entries.Take(3).Select(e => e.Action));
        var delete = Assert.Single(queue.Entries[1].Steps);
        Assert.Equal(PendingStepKind.Move, delete.Kind);
        Assert.Equal(@"D:\To be deleted\Moss.Grove.1.var", delete.Destination);
        var extract = queue.Entries[2].Steps;
        Assert.All(extract, s => Assert.Equal(PendingStepKind.Extract, s.Kind));
        Assert.Equal(["Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi", "Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmb"], extract.Select(s => s.Entry));
        Assert.Equal(@"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmb", extract[1].Destination);
    }

    [Fact]
    public void An_extract_in_the_action_log_from_0_9_1_reads()
    {
        var read = new ActionLog(Copy()).ReadAll();

        Assert.Equal(0, read.UnreadableLines);
        var entry = Assert.Single(read.Entries);
        Assert.Equal(FileOpKind.Extract, entry.Action);
        Assert.Equal(@"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi", entry.Destination);
    }

    [Fact]
    public void The_upgrade_backup_from_0_9_1_keeps_what_cant_be_rebuilt()
    {
        var backup = UpgradeBackup.Run(Copy(), "9.9.9", When);

        Assert.NotNull(backup);
        Assert.EndsWith("2026-12-06 2100 " + Version + " to 9.9.9", backup);
        Assert.Equal(["actions.jsonl", "pending.json", "settings.json", "user.json"],
            Directory.GetFiles(backup).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>Writes the saved files with this build's code, only when asked (VM_WRITE_COMPAT_FIXTURES=&lt;version&gt;).</summary>
    [Fact]
    public void Write_the_saved_files_when_asked()
    {
        if (Environment.GetEnvironmentVariable("VM_WRITE_COMPAT_FIXTURES") != Version)
            return;
        var folder = Saved;
        Directory.CreateDirectory(folder);

        var settings = new AppSettings();
        settings.Folders.VamRoot = @"C:\VaM";
        settings.Folders.ArchiveRoot = @"D:\VaM Archive";
        settings.Folders.ToBeDeletedFolder = @"D:\To be deleted";
        settings.Ui.List("looks").HiddenLocations = ["Archive", "Inbox"];

        var user = new UserStore(folder);
        user.Load();
        user.AddTag(["Kestrel.Hana"], "keep");
        user.RecordDisabled([("Velvet.Noor.2", new DisabledPackage { Folder = "", ArchiveCopy = @"D:\VaM Archive\Velvet\Velvet.Noor.2.var", DisabledAt = When })]);

        const string Package = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var";
        const string Morph = "Custom/Atom/Person/Morphs/female/Kestrel/Nose";
        List<PendingEntry> entries =
            [
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000001"), Action = "Disable", Title = "Archive Velvet.Noor.2", StagedAt = When,
                    Steps = [PendingStep.Move(@"C:\VaM\AddonPackages\Velvet.Noor.2.var", @"D:\VaM Archive\Velvet\Velvet.Noor.2.var")],
                },
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000002"), Action = "Delete", Title = "Delete Moss.Grove.1", StagedAt = When,
                    Steps = [PendingStep.Move(@"C:\VaM\AddonPackages\Moss.Grove.1.var", @"D:\To be deleted\Moss.Grove.1.var")],
                },
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000003"), Action = "Extract", Title = "Extract morph Nose from Kestrel.Hana.1", StagedAt = When,
                    Steps =
                    [
                        PendingStep.Extract(Package, Morph + ".vmi", @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi"),
                        PendingStep.Extract(Package, Morph + ".vmb", @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmb"),
                    ],
                },
            ];
        Extend(settings, user, entries);
        new SettingsStore(folder).Save(settings);
        DataFile.Save(Path.Combine(folder, PendingQueue.FileName), new PendingFile { Entries = entries });

        var log = Path.Combine(folder, ActionLog.FileName);
        if (File.Exists(log))
            File.Delete(log);
        new ActionLog(folder).Append(new ActionLogEntry
        {
            Timestamp = When, Action = FileOpKind.Extract, Result = FileOpOutcome.Done,
            Source = Package + ":/" + Morph + ".vmi", Destination = @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi", Sha256 = new string('d', 64), Size = 82,
        });

        ExtendFiles(folder);
        DataFile.Save(Path.Combine(folder, DataFolderVersion.FileName), new DataFolderVersion { AppVersion = Version });

        foreach (var bak in Directory.GetFiles(folder, "*" + DataFile.BackupSuffix))
            File.Delete(bak);
    }

    protected sealed class NoVam : IVamProcessDetector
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
