using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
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
/// The saved data of a version from 0.9.1 on. Covers what 0.9.1 added over 0.9: the To be deleted
/// folder (R1-3), Archive and Delete entries (R1-2, R1-3) and Extract steps (R1-6). Each version keeps
/// its own folder, written once with VM_WRITE_COMPAT_FIXTURES=&lt;version&gt;; never edit a saved folder.
/// </summary>
public abstract class CompatibilitySince091Tests(string version) : IDisposable
{
    private readonly string Version = version;
    private static readonly DateTimeOffset When = new(2026, 12, 6, 21, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Saved => Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", Version);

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
    public void Archive_Delete_and_Extract_changes_from_0_9_1_load()
    {
        var queue = new PendingQueue(Copy(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(DataFileLoadStatus.Loaded, queue.LoadStatus);
        Assert.Equal(["Disable", "Delete", "Extract"], queue.Entries.Select(e => e.Action));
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
        new SettingsStore(folder).Save(settings);

        var user = new UserStore(folder);
        user.Load();
        user.AddTag(["Kestrel.Hana"], "keep");
        user.RecordDisabled([("Velvet.Noor.2", new DisabledPackage { Folder = "", ArchiveCopy = @"D:\VaM Archive\Velvet\Velvet.Noor.2.var", DisabledAt = When })]);

        const string Package = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var";
        const string Morph = "Custom/Atom/Person/Morphs/female/Kestrel/Nose";
        DataFile.Save(Path.Combine(folder, PendingQueue.FileName), new PendingFile
        {
            Entries =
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
            ],
        });

        var log = Path.Combine(folder, ActionLog.FileName);
        if (File.Exists(log))
            File.Delete(log);
        new ActionLog(folder).Append(new ActionLogEntry
        {
            Timestamp = When, Action = FileOpKind.Extract, Result = FileOpOutcome.Done,
            Source = Package + ":/" + Morph + ".vmi", Destination = @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi", Sha256 = new string('d', 64), Size = 82,
        });

        DataFile.Save(Path.Combine(folder, DataFolderVersion.FileName), new DataFolderVersion { AppVersion = Version });

        foreach (var bak in Directory.GetFiles(folder, "*" + DataFile.BackupSuffix))
            File.Delete(bak);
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
