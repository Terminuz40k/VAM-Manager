using System.Text.Json.Nodes;
using VarManager.Core.Data;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

public class DataFileMigrationTests : IDisposable
{
    // Version history of the sample file:
    //   1: { "fullName": "Creator Package" }
    //   2: split into "creator" and "package"
    //   3: added "tags", defaulting to ["imported"]
    private static readonly DataFileMigration[] Migrations =
    [
        new(1, root =>
        {
            var parts = (root["fullName"]?.GetValue<string>() ?? "").Split(' ', 2);
            root["creator"] = parts[0];
            root["package"] = parts.Length > 1 ? parts[1] : "";
            root.Remove("fullName");
        }),
        new(2, root => root["tags"] = new JsonArray("imported")),
    ];

    private readonly TempDirectory _temp = new();
    private readonly string _path;

    public DataFileMigrationTests()
    {
        _path = _temp.Combine("v.json");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Old_file_is_migrated_step_by_step_to_the_current_version()
    {
        File.WriteAllText(_path, """{ "schemaVersion": 1, "fullName": "Northlight Mira_Look" }""");

        var result = Load();

        Assert.Equal(DataFileLoadStatus.Migrated, result.Status);
        Assert.Equal(1, result.FileSchemaVersion);
        Assert.Equal(3, result.Value.SchemaVersion);
        Assert.Equal("Northlight", result.Value.Creator);
        Assert.Equal("Mira_Look", result.Value.Package);
        Assert.Equal(["imported"], result.Value.Tags);
    }

    [Fact]
    public void Migration_starts_from_the_files_own_version()
    {
        File.WriteAllText(_path, """{ "schemaVersion": "2", "creator": "Kestrel", "package": "Hana" }""");

        var result = Load();

        Assert.Equal(DataFileLoadStatus.Migrated, result.Status);
        Assert.Equal("Kestrel", result.Value.Creator);
        Assert.Equal(["imported"], result.Value.Tags);
    }

    [Fact]
    public void Missing_schema_version_counts_as_version_1()
    {
        File.WriteAllText(_path, """{ "fullName": "Velvetbox Noor" }""");

        var result = Load();

        Assert.Equal(DataFileLoadStatus.Migrated, result.Status);
        Assert.Equal("Velvetbox", result.Value.Creator);
    }

    [Fact]
    public void Current_version_is_loaded_without_migration()
    {
        File.WriteAllText(_path, """{ "schemaVersion": 3, "creator": "a", "package": "b", "tags": [] }""");

        var result = Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Empty(result.Value.Tags);
    }

    [Fact]
    public void Migrated_file_is_saved_at_the_current_version_and_the_old_one_kept_as_bak()
    {
        File.WriteAllText(_path, """{ "schemaVersion": 1, "fullName": "Northlight Mira_Look" }""");

        DataFile.Save(_path, Load().Value);

        Assert.Contains("\"schemaVersion\": 3", File.ReadAllText(_path));
        Assert.Contains("fullName", File.ReadAllText(_path + DataFile.BackupSuffix));
    }

    [Fact]
    public void A_gap_in_the_migrations_makes_the_file_unreadable_but_keeps_it()
    {
        File.WriteAllText(_path, """{ "schemaVersion": 0, "fullName": "x y" }""");

        var result = Load();

        Assert.Equal(DataFileLoadStatus.Unreadable, result.Status);
        Assert.Contains("no migration from schema version 0", result.Error);
        Assert.NotNull(result.PreservedFile);
        Assert.True(File.Exists(result.PreservedFile));
    }

    [Fact]
    public void File_from_a_newer_app_is_used_and_a_copy_is_kept()
    {
        var newer = """{ "schemaVersion": 7, "creator": "c", "package": "p", "tags": [], "futureField": 1 }""";
        File.WriteAllText(_path, newer);

        var result = Load();

        Assert.Equal(DataFileLoadStatus.LoadedNewerVersion, result.Status);
        Assert.Equal(7, result.FileSchemaVersion);
        Assert.Equal("c", result.Value.Creator);
        Assert.Equal(newer, File.ReadAllText(result.PreservedFile!));
        Assert.True(File.Exists(_path));
    }

    private DataFileLoadResult<Sample> Load() => DataFile.Load(_path, () => new Sample(), currentVersion: 3, Migrations);

    private sealed class Sample : IVersionedData
    {
        public int SchemaVersion { get; set; } = 3;

        public string? Creator { get; set; }

        public string? Package { get; set; }

        public List<string> Tags { get; set; } = [];
    }
}
