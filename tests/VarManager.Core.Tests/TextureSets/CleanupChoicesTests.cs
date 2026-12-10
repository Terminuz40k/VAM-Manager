using VarManager.Core.Data;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T9-2: the Cleanup tab's choices file follows the data file rules.</summary>
public class CleanupChoicesTests
{
    [Fact]
    public void Choices_are_saved_per_look_and_tile_and_read_back()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.Load();

        store.SetDisabled("look:Kestrel.Hana", "face", ["face-d0002", "face-d0001", "FACE-d0001"]);
        store.SetDisabled("look:Kestrel.Hana", "torso", ["torso-p0001"]);

        var again = new CleanupChoicesStore(path);
        again.Load();
        Assert.Equal(DataFileLoadStatus.Loaded, again.LoadResult!.Status);
        Assert.Equal(["face-d0001", "face-d0002"], again.Disabled("LOOK:kestrel.hana", "Face"));
        Assert.Equal(["torso-p0001"], again.Disabled("look:Kestrel.Hana", "torso"));
        Assert.Empty(again.Disabled("look:Other", "face"));
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(path));
    }

    [Fact]
    public void Clearing_a_choice_keeps_the_previous_file_as_bak()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.SetDisabled("look", "face", ["face-d0001"]);
        store.SetDisabled("look", "face", []);

        Assert.True(File.Exists(path + DataFile.BackupSuffix));
        var again = new CleanupChoicesStore(path);
        Assert.Empty(again.Disabled("look", "face"));
    }

    [Fact]
    public void A_corrupt_file_falls_back_to_the_bak_and_is_kept_aside()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.SetDisabled("look", "face", ["face-d0001"]);
        store.SetDisabled("look", "torso", ["torso-d0001"]);
        File.WriteAllText(path, "{ not json");

        var again = new CleanupChoicesStore(path);
        var result = again.Load();

        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, result.Status);
        Assert.Equal(["face-d0001"], again.Disabled("look", "face"));
        Assert.NotNull(result.PreservedFile);
        Assert.True(File.Exists(result.PreservedFile));
    }

    [Fact]
    public void A_missing_file_is_no_choices()
    {
        using var temp = new TempDirectory();
        var store = new CleanupChoicesStore(temp.Combine(CleanupChoicesStore.FileName));

        Assert.Empty(store.Disabled("look", "face"));
        // Nothing to store: no file is written.
        store.SetDisabled("look", "face", []);
        Assert.False(File.Exists(store.FilePath));
    }
}
