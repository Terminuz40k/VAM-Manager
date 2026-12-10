using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

/// <summary>
/// R0-9: data files exactly as version 0.9 wrote them, kept in tests/Fixtures/Data/0.9. Every later
/// build must load them without losing anything: a change that breaks these tests would break the
/// data of someone who updates. Never edit the saved files; add a new folder for a new version.
/// </summary>
public class CompatibilityTests : IDisposable
{
    private const string Version = "0.9";
    private static readonly DateTimeOffset When = new(2026, 12, 6, 10, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static string Saved => Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", Version);

    /// <summary>A copy of the saved files, so loading (which may write .bak files) never touches them.</summary>
    private string Copy()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(Saved))
            File.Copy(file, Path.Combine(folder, Path.GetFileName(file)));
        return folder;
    }

    [Fact]
    public void Settings_from_0_9_load()
    {
        var result = new SettingsStore(Copy()).Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Equal(@"C:\VaM", result.Value.Folders.VamRoot);
        Assert.Equal(@"D:\VaM Archive", result.Value.Folders.ArchiveRoot);
        Assert.Equal(@"C:\Downloads\VaM", result.Value.Folders.InboxFolder);
        Assert.Equal("looks", result.Value.Ui.LastSection);
        Assert.False(result.Value.Strip.KeepPluginDependencies);
        Assert.Equal(StripUsePolicy.Block, result.Value.Strip.WhenUsed);
        // U2-4: no remembered detail tab yet, so the pane opens on Overview, as before.
        Assert.Null(result.Value.Ui.DetailTab);
    }

    [Fact]
    public void Your_tags_marks_and_logs_from_0_9_load()
    {
        var user = new UserStore(Copy());
        var result = user.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.True(user.IsFavorite("Kestrel.Hana"));
        Assert.Equal(4, user.Rating("Kestrel.Hana"));
        Assert.Equal(["blonde", "Keepers & co"], user.Tags("Kestrel.Hana"));
        Assert.Equal(["Weekend"], user.CollectionsOf("Kestrel.Hana"));
        Assert.Equal(LookOverride.NotLook, user.LookOverride("Gale.Hairpack"));
        var disabled = user.Disabled("Velvet.Noor.2");
        Assert.NotNull(disabled);
        Assert.Equal("Looks", disabled.Folder);
        Assert.Equal(@"D:\VaM Archive\Velvet\Velvet.Noor.2.var", disabled.ArchiveCopy);
        var strip = Assert.Single(user.Strips("Kestrel.Hana"));
        Assert.Equal("Kestrel.Hana.1", strip.FullName);
        Assert.Equal("Moss.Gone.1", Assert.Single(strip.Dependencies).Name);
        // U1-5 added the removed code files; a strip written before has none.
        Assert.Null(strip.CodeFiles);
    }

    [Fact]
    public void Pending_changes_from_0_9_load()
    {
        var queue = new PendingQueue(Copy(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(DataFileLoadStatus.Loaded, queue.LoadStatus);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Disable", entry.Action);
        Assert.Equal("Disable Velvet.Noor.2", entry.Title);
        var step = Assert.Single(entry.Steps);
        Assert.Equal(PendingStepKind.Move, step.Kind);
        Assert.Equal(@"C:\VaM\AddonPackages\Velvet.Noor.2.var", step.Source);
    }

    [Fact]
    public void The_action_log_from_0_9_reads()
    {
        var read = new ActionLog(Copy()).ReadAll();

        Assert.Equal(0, read.UnreadableLines);
        var entry = Assert.Single(read.Entries);
        Assert.Equal(FileOpKind.Move, entry.Action);
        Assert.Equal(FileOpOutcome.Done, entry.Result);
        Assert.Equal(@"C:\Downloads\VaM\Kestrel.Hana.1.var", entry.Source);
        Assert.Equal(When, entry.Timestamp);
    }

    [Fact]
    public void The_index_from_0_9_loads_without_a_full_rescan()
    {
        var result = new IndexStore(Copy()).Load();

        Assert.False(result.NeedsFullRescan);
        var hair = Assert.Single(result.Index.Records, r => r.FullName == "Gale.Hairpack.2");
        Assert.Equal("Bob", Assert.Single(hair.Content!.Wearables!).Name);
        Assert.False(hair.NeedsReread);
        // T8-1: no texture sets yet. A refresh scans the file once for them, without rereading it.
        Assert.Null(hair.Content.TextureSets);
        Assert.True(hair.NeedsTextureCheck);
    }

    [Fact]
    public void The_upgrade_backup_keeps_what_cant_be_rebuilt()
    {
        var folder = Copy();

        var backup = UpgradeBackup.Run(folder, "9.9.9", When);

        Assert.NotNull(backup);
        Assert.EndsWith("2026-12-06 1000 " + Version + ".0 to 9.9.9", backup);
        Assert.Equal(["actions.jsonl", "pending.json", "settings.json", "user.json"],
            Directory.GetFiles(backup).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        // The next start of the same version backs nothing up.
        Assert.Null(UpgradeBackup.Run(folder, "9.9.9", When));
    }

    /// <summary>
    /// Writes the saved files with this build's code. Runs only when asked
    /// (VM_WRITE_COMPAT_FIXTURES=0.9), once, when a version is released; then the files are committed.
    /// </summary>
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
        settings.Folders.InboxFolder = @"C:\Downloads\VaM";
        settings.Ui.LastSection = "looks";
        settings.Strip.KeepPluginDependencies = false;
        settings.Strip.WhenUsed = StripUsePolicy.Block;
        new SettingsStore(folder).Save(settings);

        var user = new UserStore(folder);
        user.Load();
        user.SetFavorite(["Kestrel.Hana"], true);
        user.SetRating(["Kestrel.Hana"], 4);
        user.AddTag(["Kestrel.Hana"], "blonde");
        user.AddTag(["Kestrel.Hana"], "Keepers & co");
        user.AddToCollection(["Kestrel.Hana"], "Weekend");
        user.SetLookOverride("Gale.Hairpack", LookOverride.NotLook);
        user.RecordDisabled([("Velvet.Noor.2", new DisabledPackage { Folder = "Looks", ArchiveCopy = @"D:\VaM Archive\Velvet\Velvet.Noor.2.var", DisabledAt = When })]);
        user.RecordStrip(new StripRecord
        {
            FullName = "Kestrel.Hana.1", StrippedAt = When, OriginalSha256 = new string('a', 64), StrippedSha256 = new string('b', 64),
            ArchiveCopy = @"D:\VaM Archive\Kestrel\Kestrel.Hana.1.var",
            Dependencies = [new StrippedDependency { Name = "Moss.Gone.1", Json = "{ \"dependencies\" : { } }" }],
        });

        DataFile.Save(Path.Combine(folder, PendingQueue.FileName), new PendingFile
        {
            Entries =
            [
                new PendingEntry
                {
                    Id = new Guid("11111111-2222-3333-4444-555555555555"), Action = "Disable", Title = "Disable Velvet.Noor.2", StagedAt = When,
                    Steps = [new PendingStep { Kind = PendingStepKind.Move, Source = @"C:\VaM\AddonPackages\Velvet.Noor.2.var", Destination = @"D:\VaM Archive\_disabled\Velvet.Noor.2.var" }],
                },
            ],
        });

        var log = Path.Combine(folder, ActionLog.FileName);
        if (File.Exists(log))
            File.Delete(log);
        new ActionLog(folder).Append(new ActionLogEntry
        {
            Timestamp = When, Action = FileOpKind.Move, Result = FileOpOutcome.Done,
            Source = @"C:\Downloads\VaM\Kestrel.Hana.1.var", Destination = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var", Sha256 = new string('c', 64), Size = 1234,
        });

        new IndexStore(folder).Save(new PackageIndex(
        [
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Gale.Hairpack.2.var", Location = PackageLocation.AddonPackages, FullName = "Gale.Hairpack.2",
                Creator = "Gale", Package = "Hairpack", Version = 2, Size = 5000, ModifiedUtc = When.UtcDateTime,
                Content = new IndexContent
                {
                    Hair = 1, Wearables = [new WearableItem("Custom/Hair/Female/Gale/Bob/Bob.vam", "Bob", "Gale", "Head,Short", "HairFemale")], WearableUses = [],
                },
            },
        ]));

        DataFile.Save(Path.Combine(folder, DataFolderVersion.FileName), new DataFolderVersion { AppVersion = Version + ".0" });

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
