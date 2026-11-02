using VarManager.Core.Data;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

public class DataFileTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _path;

    public DataFileTests()
    {
        _path = _temp.Combine("sample.json");
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Missing_file_returns_defaults()
    {
        var result = DataFile.Load(_path, () => new Sample { Name = "default" });

        Assert.Equal(DataFileLoadStatus.Missing, result.Status);
        Assert.Equal("default", result.Value.Name);
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        DataFile.Save(_path, new Sample { Name = "Mira", Count = 3 });

        var result = DataFile.Load(_path, () => new Sample());

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Equal("Mira", result.Value.Name);
        Assert.Equal(3, result.Value.Count);
        Assert.Equal(1, result.Value.SchemaVersion);
    }

    [Fact]
    public void Save_creates_the_folder()
    {
        var nested = _temp.Combine("a", "b", "sample.json");

        DataFile.Save(nested, new Sample());

        Assert.True(File.Exists(nested));
    }

    [Fact]
    public void Second_save_keeps_previous_version_as_bak()
    {
        DataFile.Save(_path, new Sample { Name = "first" });
        DataFile.Save(_path, new Sample { Name = "second" });

        Assert.Contains("second", File.ReadAllText(_path));
        Assert.Contains("first", File.ReadAllText(_path + DataFile.BackupSuffix));
        Assert.False(File.Exists(_path + DataFile.TempSuffix));
    }

    [Fact]
    public void Corrupt_file_falls_back_to_bak_and_is_kept_aside()
    {
        DataFile.Save(_path, new Sample { Name = "good" });
        DataFile.Save(_path, new Sample { Name = "newer" });
        File.WriteAllText(_path, "{ this is not json");

        var result = DataFile.Load(_path, () => new Sample { Name = "default" });

        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, result.Status);
        Assert.Equal("good", result.Value.Name);
        Assert.NotNull(result.Error);
        Assert.NotNull(result.PreservedCorruptFile);
        Assert.Equal("{ this is not json", File.ReadAllText(result.PreservedCorruptFile!));
        Assert.False(File.Exists(_path));
    }

    [Fact]
    public void Corrupt_file_and_corrupt_bak_return_defaults_without_throwing()
    {
        File.WriteAllText(_path, "garbage");
        File.WriteAllText(_path + DataFile.BackupSuffix, "also garbage");

        var result = DataFile.Load(_path, () => new Sample { Name = "default" });

        Assert.Equal(DataFileLoadStatus.Unreadable, result.Status);
        Assert.Equal("default", result.Value.Name);
        Assert.NotNull(result.PreservedCorruptFile);
        Assert.True(File.Exists(_path + DataFile.BackupSuffix));
    }

    [Fact]
    public void Null_json_counts_as_unreadable()
    {
        File.WriteAllText(_path, "null");

        var result = DataFile.Load(_path, () => new Sample { Name = "default" });

        Assert.Equal(DataFileLoadStatus.Unreadable, result.Status);
        Assert.Equal("default", result.Value.Name);
    }

    [Fact]
    public void Missing_file_with_bak_loads_the_bak()
    {
        File.WriteAllText(_path + DataFile.BackupSuffix, """{ "schemaVersion": 1, "name": "from bak" }""");

        var result = DataFile.Load(_path, () => new Sample());

        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, result.Status);
        Assert.Equal("from bak", result.Value.Name);
    }

    [Fact]
    public void Save_after_fallback_does_not_overwrite_the_corrupt_file()
    {
        DataFile.Save(_path, new Sample { Name = "good" });
        DataFile.Save(_path, new Sample { Name = "newer" });
        File.WriteAllText(_path, "broken");
        var loaded = DataFile.Load(_path, () => new Sample());

        DataFile.Save(_path, loaded.Value);

        Assert.Equal("broken", File.ReadAllText(loaded.PreservedCorruptFile!));
        Assert.Equal("good", DataFile.Load(_path, () => new Sample()).Value.Name);
    }

    [Fact]
    public void Reading_is_lenient()
    {
        File.WriteAllText(_path, "﻿{\n  // comment\n  \"SchemaVersion\": \"1\",\n  \"NAME\": \"lenient\",\n  \"count\": \"7\",\n}");

        var result = DataFile.Load(_path, () => new Sample());

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Equal("lenient", result.Value.Name);
        Assert.Equal(7, result.Value.Count);
    }

    [Fact]
    public void Writing_uses_camel_case_and_schema_version()
    {
        DataFile.Save(_path, new Sample { Name = "x" });

        var json = File.ReadAllText(_path);

        Assert.Contains("\"schemaVersion\": 1", json);
        Assert.Contains("\"name\": \"x\"", json);
    }

    private sealed class Sample : IVersionedData
    {
        public int SchemaVersion { get; set; } = 1;

        public string? Name { get; set; }

        public int Count { get; set; }
    }
}
