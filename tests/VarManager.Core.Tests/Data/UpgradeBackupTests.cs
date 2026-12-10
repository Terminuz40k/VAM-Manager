using VarManager.Core.Data;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

/// <summary>R0-9: the data folder is backed up before a different version uses it.</summary>
public class UpgradeBackupTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 6, 9, 5, 0, TimeSpan.Zero);
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void A_new_data_folder_needs_no_backup()
    {
        var folder = _temp.Combine("VarManagerData");

        Assert.Null(UpgradeBackup.Run(folder, "0.9.0", When));
        Assert.True(File.Exists(Path.Combine(folder, DataFolderVersion.FileName)));
        Assert.False(Directory.Exists(Path.Combine(folder, UpgradeBackup.FolderName)));
    }

    [Fact]
    public void Data_from_before_version_numbers_is_backed_up_once_with_its_bak_copies()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "user.json"), "{ \"schemaVersion\": 1 }");
        File.WriteAllText(Path.Combine(folder, "user.json.bak"), "{ \"schemaVersion\": 1 }");
        File.WriteAllText(Path.Combine(folder, "index.json"), "{ }");

        var backup = UpgradeBackup.Run(folder, "0.9.0", When);

        Assert.NotNull(backup);
        Assert.Equal("2026-12-06 0905 before 0.9 to 0.9.0", Path.GetFileName(backup));
        // The index is rebuilt by a Refresh, so it isn't copied.
        Assert.Equal(["user.json", "user.json.bak"], Directory.GetFiles(backup).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Null(UpgradeBackup.Run(folder, "0.9.0", When));
    }

    [Fact]
    public void The_cleanup_choices_are_backed_up_before_another_version_uses_them()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "cleanupchoices.json"), "{ \"schemaVersion\": 1 }");
        UpgradeBackup.Run(folder, "0.9.0", When);

        var backup = UpgradeBackup.Run(folder, "1.0.0", When);

        Assert.NotNull(backup);
        Assert.Equal("{ \"schemaVersion\": 1 }", File.ReadAllText(Path.Combine(backup, "cleanupchoices.json")));
    }

    [Fact]
    public void Package_projects_and_painted_masks_are_copied_into_their_own_sub_folders()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(Path.Combine(folder, "PackageProjects"));
        Directory.CreateDirectory(Path.Combine(folder, "CleanupMasks", "sub"));
        File.WriteAllText(Path.Combine(folder, "PackageProjects", "abc.json"), "{ \"creator\": \"Wren\" }");
        File.WriteAllText(Path.Combine(folder, "PackageProjects", "abc.json.bak"), "{ }");
        File.WriteAllText(Path.Combine(folder, "PackageProjects", "notes.txt"), "x");
        File.WriteAllText(Path.Combine(folder, "CleanupMasks", "fix_01.png"), "png");
        File.WriteAllText(Path.Combine(folder, "CleanupMasks", "sub", "deep.png"), "png");
        File.WriteAllText(Path.Combine(folder, DataFolderVersion.FileName), "{ \"schemaVersion\": 1, \"appVersion\": \"0.9.9\" }");

        var backup = UpgradeBackup.Run(folder, "1.0.0", When);

        Assert.NotNull(backup);
        Assert.Equal(["abc.json", "abc.json.bak"], Directory.GetFiles(Path.Combine(backup, "PackageProjects")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Equal("{ \"creator\": \"Wren\" }", File.ReadAllText(Path.Combine(backup, "PackageProjects", "abc.json")));
        Assert.Equal(["fix_01.png"], Directory.GetFiles(Path.Combine(backup, "CleanupMasks")).Select(Path.GetFileName));
        Assert.False(Directory.Exists(Path.Combine(backup, "CleanupMasks", "sub")));
    }

    [Fact]
    public void Going_back_to_an_older_version_is_backed_up_too_and_names_never_clash()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "settings.json"), "{ \"schemaVersion\": 1 }");
        UpgradeBackup.Run(folder, "0.9.0", When);

        var newer = UpgradeBackup.Run(folder, "1.0.0", When);
        var older = UpgradeBackup.Run(folder, "0.9.0", When);
        var again = UpgradeBackup.Run(folder, "1.0.0", When);

        Assert.Equal("2026-12-06 0905 0.9.0 to 1.0.0", Path.GetFileName(newer));
        Assert.Equal("2026-12-06 0905 1.0.0 to 0.9.0", Path.GetFileName(older));
        Assert.Equal("2026-12-06 0905 0.9.0 to 1.0.0 (2)", Path.GetFileName(again));
    }

    [Theory]
    [InlineData("0.9.0", "0.9")]
    [InlineData("0.9.1", "0.9.1")]
    [InlineData("1.0.0", "1.0")]
    public void The_title_shows_a_short_version(string version, string shown)
    {
        Assert.Equal(shown, AppVersion.Short(version));
    }

    [Fact]
    public void This_build_is_0_9_12()
    {
        Assert.Equal("0.9.12", AppVersion.Current);
    }
}
