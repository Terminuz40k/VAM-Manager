using VarManager.Core.Data;
using VarManager.Core.Shared;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T8-3: the character to UV set map in app data follows the data file rules.</summary>
public class CharacterUvSetStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.FromHours(1));

    private static void WriteBridge(string folder, params CharacterUvSet[] characters)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, CharacterUvSets.FileName), CharacterUvSets.ToJson(characters, "2026-12-10T12:00:00+01:00"));
    }

    [Fact]
    public void The_plugins_pairs_are_imported_saved_and_read_back()
    {
        using var temp = new TempDirectory();
        var bridge = temp.Combine("PluginData");
        WriteBridge(bridge,
            new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female", Gender = "female" },
            new CharacterUvSet { Character = "Female 3", UvSet = "UV: Olympia", Gender = "female" });
        var store = new CharacterUvSetStore(temp.Path);

        Assert.True(store.Import(bridge, Now));

        var again = new CharacterUvSetStore(temp.Path);
        again.Load();
        Assert.Equal(DataFileLoadStatus.Loaded, again.LoadResult!.Status);
        Assert.Equal(["Female 3", "Lexi"], again.Entries.Select(e => e.Character));
        Assert.Equal("Lexi", again.CharacterFor("Base Female"));
        Assert.Equal("Female 3", again.CharacterFor("UV: Olympia"));
        Assert.Null(again.CharacterFor("Base Male"));
        Assert.Null(again.CharacterFor(null));
        Assert.Equal(Now, again.Entries[1].Seen);
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void An_unchanged_import_doesnt_save_and_a_changed_one_updates_the_entry()
    {
        using var temp = new TempDirectory();
        var bridge = temp.Combine("PluginData");
        WriteBridge(bridge, new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female", Gender = "female" });
        var store = new CharacterUvSetStore(temp.Path);
        store.Import(bridge, Now);
        var written = File.GetLastWriteTimeUtc(store.FilePath);

        Assert.False(store.Import(bridge, Now.AddHours(1)));
        Assert.False(File.Exists(store.FilePath + DataFile.BackupSuffix)); // not saved again

        WriteBridge(bridge, new CharacterUvSet { Character = "Lexi", UvSet = "UV: Other", Gender = "female" }, new CharacterUvSet { Character = "Kayla", UvSet = "UV: Base Female" });
        Assert.True(store.Import(bridge, Now.AddHours(2)));
        var again = new CharacterUvSetStore(temp.Path);
        Assert.Equal("Kayla", again.CharacterFor("Base Female"));
        Assert.Equal("UV: Other", again.Entries.Single(e => e.Character == "Lexi").UvSet);
        Assert.Equal(Now.AddHours(2), again.Entries.Single(e => e.Character == "Lexi").Seen);
        Assert.True(File.Exists(store.FilePath + DataFile.BackupSuffix));
        Assert.True(written <= File.GetLastWriteTimeUtc(store.FilePath));
    }

    [Fact]
    public void Characters_the_plugin_no_longer_reports_are_kept()
    {
        using var temp = new TempDirectory();
        var bridge = temp.Combine("PluginData");
        WriteBridge(bridge, new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female" });
        var store = new CharacterUvSetStore(temp.Path);
        store.Import(bridge, Now);
        WriteBridge(bridge, new CharacterUvSet { Character = "Female 3", UvSet = "UV: Olympia" });

        store.Import(bridge, Now);

        Assert.Equal(["Female 3", "Lexi"], new CharacterUvSetStore(temp.Path).Entries.Select(e => e.Character));
    }

    [Fact]
    public void A_missing_newer_or_broken_bridge_file_changes_nothing()
    {
        using var temp = new TempDirectory();
        var bridge = temp.Combine("PluginData");
        var store = new CharacterUvSetStore(temp.Path);

        Assert.False(store.Import(bridge, Now)); // no folder
        Assert.Null(store.ImportProblem);
        Assert.False(store.Import(null, Now));

        Directory.CreateDirectory(bridge);
        File.WriteAllText(Path.Combine(bridge, CharacterUvSets.FileName), "{ \"schemaVersion\" : 9, \"characters\" : [ { \"character\" : \"Lexi\", \"uvSet\" : \"x\" } ] }");
        Assert.False(store.Import(bridge, Now));
        Assert.Contains("newer", store.ImportProblem);

        File.WriteAllText(Path.Combine(bridge, CharacterUvSets.FileName), "{ broken");
        Assert.False(store.Import(bridge, Now));
        Assert.NotNull(store.ImportProblem);

        Assert.Empty(store.Entries);
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void A_corrupt_file_falls_back_to_the_backup_and_never_throws()
    {
        using var temp = new TempDirectory();
        var bridge = temp.Combine("PluginData");
        var store = new CharacterUvSetStore(temp.Path);
        WriteBridge(bridge, new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female" });
        store.Import(bridge, Now);
        WriteBridge(bridge, new CharacterUvSet { Character = "Kayla", UvSet = "UV: Base Female" });
        store.Import(bridge, Now); // the first version is now the .bak
        File.WriteAllText(store.FilePath, "{ not json");

        var again = new CharacterUvSetStore(temp.Path);
        again.Load();

        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, again.LoadResult!.Status);
        Assert.Equal(["Lexi"], again.Entries.Select(e => e.Character));
        Assert.NotNull(again.LoadResult.PreservedFile); // the bad file is kept aside
    }

    [Fact]
    public void A_file_written_by_hand_or_by_a_newer_version_loads_leniently_and_keeps_unknown_fields()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, CharacterUvSetStore.FileName);
        File.WriteAllText(path, """
            // no schemaVersion: the first schema
            { "characters": [ { "character": "Lexi", "uvSet": "UV: Base Female", "futureField": 3 }, { "uvSet": "no name" }, null, ],
              "futureTop": "kept" }
            """);
        var store = new CharacterUvSetStore(temp.Path);

        store.Load();

        Assert.Equal(DataFileLoadStatus.Loaded, store.LoadResult!.Status);
        var lexi = Assert.Single(store.Entries);
        Assert.Equal("", lexi.Gender);
        var bridge = temp.Combine("PluginData");
        WriteBridge(bridge, new CharacterUvSet { Character = "Kayla", UvSet = "UV: Base Female" });
        store.Import(bridge, Now);
        var saved = File.ReadAllText(path);
        Assert.Contains("futureField", saved);
        Assert.Contains("futureTop", saved);
    }
}
