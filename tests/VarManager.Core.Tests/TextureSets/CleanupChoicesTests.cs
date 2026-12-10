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
    public void Spots_are_saved_with_their_place_and_read_back()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        new CleanupChoicesStore(path).SetSpots("look", "face",
            [new CleanupSpot { Id = "face-d0002", X = 40.5, Y = 50, Radius = 4, Resolution = 4096 }, new CleanupSpot { Id = "face-p0001", X = 900, Y = 1200, Radius = 30, Resolution = 4096 }]);

        var again = new CleanupChoicesStore(path);
        var spots = again.Spots("look", "face");

        Assert.Equal(["face-d0002", "face-p0001"], spots.Select(s => s.Id));
        Assert.Equal((40.5, 50.0, 4.0, 4096), (spots[0].X, spots[0].Y, spots[0].Radius, spots[0].Resolution));
        Assert.Equal(["face-d0002", "face-p0001"], again.Disabled("look", "face"));
    }

    [Fact]
    public void A_choice_saved_with_ids_only_comes_back_as_spots_without_a_place()
    {
        using var temp = new TempDirectory();
        var store = new CleanupChoicesStore(temp.Combine(CleanupChoicesStore.FileName));
        store.SetDisabled("look", "face", ["face-d0001"]);

        var spot = Assert.Single(store.Spots("look", "face"));
        Assert.Equal(("face-d0001", 0), (spot.Id, spot.Resolution));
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
    public void Painted_masks_are_saved_per_look_and_tile_beside_the_spots_and_read_back()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.SetSpots("look", "face", [new CleanupSpot { Id = "face-d0001", X = 10, Y = 20, Radius = 3, Resolution = 1024 }]);
        store.SetMasks("look", "face",
        [
            new CleanupMask { Role = "protect", File = "protect_00112233aabbccdd.png", Resolution = 1024 },
            new CleanupMask { Role = "fix", File = "", Resolution = 1024, Region = "areola", Op = "subtract" },
        ]);
        // A later untick keeps the masks, and the masks keep the spots.
        store.SetSpots("look", "face", [new CleanupSpot { Id = "face-d0002", X = 30, Y = 40, Radius = 3, Resolution = 1024 }]);

        var again = new CleanupChoicesStore(path);
        var masks = again.Masks("LOOK", "Face");
        Assert.Equal(["fix", "protect"], masks.Select(m => m.Role));
        Assert.Equal(("", "areola", "subtract"), (masks[0].File, masks[0].Region, masks[0].Op));
        Assert.Equal(("protect_00112233aabbccdd.png", 1024, (string?)null), (masks[1].File, masks[1].Resolution, masks[1].Region));
        Assert.Equal(["face-d0002"], again.Disabled("look", "face"));
        Assert.Empty(again.Masks("look", "torso"));
    }

    [Fact]
    public void Storing_the_same_masks_again_writes_nothing()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        var store = new CleanupChoicesStore(path);
        store.SetMasks("look", "face", [new CleanupMask { Role = "fix", File = "fix_aa.png", Resolution = 256 }]);
        var written = File.GetLastWriteTimeUtc(path);
        File.SetLastWriteTimeUtc(path, written.AddMinutes(-5));

        store.SetMasks("look", "face", [new CleanupMask { Role = "fix", File = "fix_aa.png", Resolution = 256 }]);

        Assert.Equal(written.AddMinutes(-5), File.GetLastWriteTimeUtc(path));
    }

    /// <summary>A file as T9-2a (0.9.9 era) wrote it, without the masks field: it loads, and keeps its spots when masks are added.</summary>
    [Fact]
    public void A_file_from_before_the_masks_loads_and_keeps_its_choices()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        File.WriteAllText(path, """
            {
              "schemaVersion": 1,
              "choices": [
                {
                  "look": "look:Kestrel.Hana",
                  "tile": "face",
                  "disabled": [ "face-d0001" ],
                  "spots": [ { "id": "face-d0001", "x": 40, "y": 50, "radius": 4, "resolution": 256 } ],
                  "changed": "2026-12-10T10:00:00+01:00"
                }
              ]
            }
            """);

        var store = new CleanupChoicesStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Empty(store.Masks("look:Kestrel.Hana", "face"));
        Assert.Equal(["face-d0001"], store.Disabled("look:Kestrel.Hana", "face"));

        store.SetMasks("look:Kestrel.Hana", "face", [new CleanupMask { Role = "protect", File = "protect_aa.png", Resolution = 256 }]);
        var again = new CleanupChoicesStore(path);
        Assert.Equal((40.0, 50.0), (again.Spots("look:Kestrel.Hana", "face")[0].X, again.Spots("look:Kestrel.Hana", "face")[0].Y));
        Assert.Equal("protect_aa.png", Assert.Single(again.Masks("look:Kestrel.Hana", "face")).File);
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(path));
    }

    /// <summary>Fields a newer version writes (on the file, a choice and a mask) survive a load and a save here.</summary>
    [Fact]
    public void Fields_from_a_newer_version_survive_a_save()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        File.WriteAllText(path, """
            {
              "schemaVersion": 1,
              "futureFile": "keep-file",
              "choices": [
                {
                  "look": "look", "tile": "face", "disabled": [], "spots": [],
                  "masks": [ { "role": "fix", "file": "fix_aa.png", "resolution": 256, "futureMask": { "softness": 0.3 } } ],
                  "futureChoice": [ 1, 2 ]
                }
              ]
            }
            """);

        var store = new CleanupChoicesStore(path);
        store.SetSpots("look", "face", [new CleanupSpot { Id = "face-d0001", X = 1, Y = 2, Radius = 3, Resolution = 256 }]);
        // The app writes the layer again as a new object, without the field it doesn't know.
        store.SetMasks("look", "face", [new CleanupMask { Role = "fix", File = "fix_bb.png", Resolution = 256 }]);

        var text = File.ReadAllText(path);
        Assert.Contains("\"futureFile\": \"keep-file\"", text);
        Assert.Contains("\"futureChoice\"", text);
        Assert.Contains("\"softness\": 0.3", text);
        Assert.Contains("fix_bb.png", text);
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

    [Fact]
    public void Sensitivity_a_layer_switched_off_and_a_removed_spot_are_saved_and_read_back_and_absent_in_an_older_file()
    {
        using var temp = new TempDirectory();
        var path = temp.Combine(CleanupChoicesStore.FileName);
        // A file as 0.9.11 wrote it: no sensitivity, no off, no removed.
        File.WriteAllText(path, """
            {
              "schemaVersion": 1,
              "choices": [
                { "look": "look", "tile": "face", "disabled": [ "face-d0001" ],
                  "spots": [ { "id": "face-d0001", "x": 10.5, "y": 20.5, "radius": 3, "resolution": 256 } ],
                  "masks": [ { "role": "fix", "file": "fix_aa.png", "resolution": 256, "region": null, "op": null } ],
                  "changed": "2026-12-09T10:00:00+01:00" }
              ]
            }
            """);
        var store = new CleanupChoicesStore(path);
        Assert.Null(store.Sensitivity("look", "face"));
        Assert.Null(store.Masks("look", "face").Single().Off);
        Assert.Null(store.Spots("look", "face").Single().Removed);
        var removed = store.Spots("look", "face").Single();
        removed.Removed = true;
        store.SetSpots("look", "face", [removed]);

        store.SetSensitivity("look", "face", 0.7);
        store.SetMasks("look", "face", [new CleanupMask { Role = "fix", File = "fix_aa.png", Resolution = 256, Off = true }]);
        store.SetSensitivity("look", "torso", 0.2);

        var again = new CleanupChoicesStore(path);
        Assert.Equal(0.7, again.Sensitivity("look", "face"));
        Assert.Equal(0.2, again.Sensitivity("look", "torso"));
        Assert.True(again.Masks("look", "face").Single().Off);
        Assert.True(again.Spots("look", "face").Single().Removed);
        Assert.Equal(["face-d0001"], again.Disabled("look", "face"));
        Assert.Null(again.Sensitivity("other", "face"));

        // Back to the default and on: the fields are left out of the file again.
        again.SetSensitivity("look", "face", null);
        again.SetMasks("look", "face", [new CleanupMask { Role = "fix", File = "fix_aa.png", Resolution = 256 }]);
        again.SetSpots("look", "face", [new CleanupSpot { Id = "face-d0001", X = 10.5, Y = 20.5, Radius = 3, Resolution = 256 }]);
        var text = File.ReadAllText(path);
        Assert.DoesNotContain("\"off\"", text);
        Assert.DoesNotContain("\"removed\"", text);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "\"sensitivity\""));
    }
}
