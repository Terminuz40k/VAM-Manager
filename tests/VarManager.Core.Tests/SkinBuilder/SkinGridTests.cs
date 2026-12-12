using VarManager.Core.Data;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.SkinBuilder;

/// <summary>
/// T13-3: which tray map goes in which slot, the UV set check with its matching characters, what the grid
/// writes into a skin preset, and the file the work in progress is kept in.
/// </summary>
public class SkinGridTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly Func<string, bool> NoneMissing = _ => false;

    private static readonly IReadOnlyList<CharacterUvSet> Known =
    [
        new CharacterUvSet { Character = "Bess", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Adam", UvSet = "UV: Base Female", Gender = "male" },
        new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Female 3", UvSet = "UV: Olympia", Gender = "female" },
    ];

    private static SkinGrid NewGrid() => new(new SkinGridFile());

    private static SkinTrayGroup Group(string tool, string source, params (string Kind, string File)[] maps) => new()
    {
        Id = source, Tool = tool, Source = source, IsSet = tool == SkinTrayTools.SetJob,
        Items = [.. maps.Select(m => new SkinTrayItem { Id = m.File, Kind = m.Kind, Path = @"C:\out\" + m.File })],
    };

    /// <summary>A converted skin: D, S, G and N of every region, as the tray holds it.</summary>
    private static SkinTrayGroup Converted(string name = "demo") =>
        Group(SkinTrayTools.Convert, name, [.. SkinTrayKinds.TileMaps.Select(k => (k, $"{name}_{k}.png"))]);

    private static string? File(SkinGrid grid, SkinRegion region, SkinMap map) => Path.GetFileName(grid[region, map]?.Path);

    // ---- filling ----

    [Fact]
    public void A_converted_set_fills_every_slot_it_has_a_map_for()
    {
        var grid = NewGrid();
        var fill = grid.FillFromSend(Converted(), NoneMissing);

        Assert.NotNull(fill);
        Assert.Equal(16, fill.Filled.Count);
        Assert.Empty(fill.Missing);
        foreach (var region in SkinGrid.Regions)
        {
            foreach (var map in SkinGrid.Maps)
            {
                var expected = map is SkinMap.Detail or SkinMap.Decal ? null : $"demo_{region}-{map}.png".ToLowerInvariant();
                Assert.Equal(expected, File(grid, region, map));
            }
        }
        Assert.Equal("Convert · demo", grid[SkinRegion.Face, SkinMap.Diffuse]!.Source);
        Assert.False(grid.File.Edited);
    }

    [Fact]
    public void With_several_maps_for_a_slot_the_plain_one_fills_it_and_extras_never_do()
    {
        var set = Group(SkinTrayTools.SetJob, "skin",
            ("makeup-face", "mu1.png"), ("lip-map", "lips.png"), ("face-diffuse", "face.png"), ("face-diffuse", "face_b.png"),
            ("makeup-detail", "mu1_detail.png"), ("lip-detail", "lip_detail.png"), ("face-detail", "detail.png"), ("face-detail-merged", "merged.png"),
            ("lip-decal", "lip_decal.png"), ("eye", "eyes.png"), ("other", "x.png"));
        var grid = NewGrid();
        var fill = grid.FillFromSend(set, NoneMissing)!;

        Assert.Equal([(SkinRegion.Face, SkinMap.Diffuse), (SkinRegion.Face, SkinMap.Detail)], fill.Filled);
        Assert.Equal("face.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("merged.png", File(grid, SkinRegion.Face, SkinMap.Detail));
        // All of them are offered for the slot, the one that fills it first; not the lip map, black around the mouth.
        Assert.Equal(["face.png", "face_b.png", "mu1.png"],
            SkinGrid.Candidates(set, SkinRegion.Face, SkinMap.Diffuse).Select(i => Path.GetFileName(i.Path)));
        Assert.Equal(["lip_decal.png"], SkinGrid.Candidates(set, SkinRegion.Face, SkinMap.Decal).Select(i => Path.GetFileName(i.Path)));

        // Only a make-up face: it is the face.
        grid = NewGrid();
        Assert.NotNull(grid.FillFromSend(Group(SkinTrayTools.SetJob, "mu", ("makeup-face", "mu1.png")), NoneMissing));
        Assert.Equal("mu1.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        // Only extras: nothing to fill with.
        grid = NewGrid();
        var extras = Group(SkinTrayTools.SetJob, "lips", ("lip-map", "lips.png"), ("lip-detail", "lip_detail.png"));
        Assert.False(SkinGrid.CanFill(extras));
        Assert.Null(grid.FillFromSend(extras, NoneMissing));
        Assert.True(grid.IsEmpty);
    }

    [Fact]
    public void A_missing_file_is_passed_over_for_the_next_one_and_reported_when_there_is_none()
    {
        var set = Group(SkinTrayTools.Convert, "demo", ("face-diffuse", "gone.png"), ("face-diffuse", "face.png"), ("torso-diffuse", "gone_torso.png"), ("limbs-diffuse", "limbs.png"));
        var grid = NewGrid();
        var fill = grid.FillFromSend(set, p => p.Contains("gone"))!;

        Assert.Equal("face.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        Assert.Null(grid[SkinRegion.Torso, SkinMap.Diffuse]);
        Assert.Equal([(SkinRegion.Torso, SkinMap.Diffuse)], fill.Missing);

        // Every file gone: the maps in the grid stay.
        Assert.Null(grid.FillFromSend(Converted("other"), _ => true));
        Assert.Equal("face.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
    }

    [Fact]
    public void A_new_set_replaces_a_grid_only_the_app_filled_never_one_the_user_changed()
    {
        var grid = NewGrid();
        grid.FillFromSend(Converted("first"), NoneMissing);
        // The whole grid: no map of the first skin stays between the second one's.
        var second = Group(SkinTrayTools.Convert, "second", ("face-diffuse", "second_face.png"));
        Assert.NotNull(grid.FillFromSend(second, NoneMissing));
        Assert.Equal("second_face.png", Path.GetFileName(Assert.Single(grid.Filled).Path));

        // A single tool's maps may be another look's: never by themselves over a filled grid.
        var cleaned = Group(SkinTrayTools.Cleanup, "look", ("face-diffuse", "clean.png"));
        Assert.Null(grid.FillFromSend(cleaned, NoneMissing));

        grid.PutFile(SkinRegion.Torso, SkinMap.Diffuse, @"C:\mine\torso.png");
        Assert.Null(grid.FillFromSend(Converted("third"), NoneMissing));
        Assert.Equal(2, grid.Filled.Count);

        // Fill grid, pressed by the user: the group's slots are replaced, the others stay.
        var fill = grid.Fill(cleaned, NoneMissing);
        Assert.Equal([(SkinRegion.Face, SkinMap.Diffuse)], fill.Filled);
        Assert.Equal("clean.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("torso.png", File(grid, SkinRegion.Torso, SkinMap.Diffuse));

        // Emptied: the next send fills it again.
        grid.ClearAll();
        Assert.NotNull(grid.FillFromSend(cleaned, NoneMissing));
    }

    [Fact]
    public void Slots_are_changed_and_emptied_one_at_a_time()
    {
        var grid = NewGrid();
        var set = Group(SkinTrayTools.SetJob, "skin", ("face-diffuse", "face.png"), ("makeup-face", "mu1.png"));
        grid.Fill(set, NoneMissing);
        Assert.True(grid.File.Edited); // the user's choice of maps, also on an empty grid
        Assert.Null(grid.FillFromSend(Converted("other"), NoneMissing));
        Assert.Equal("face.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        grid.Put(SkinRegion.Face, SkinMap.Diffuse, set, set.Items[1]);
        Assert.Equal("mu1.png", File(grid, SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("makeup-face", grid[SkinRegion.Face, SkinMap.Diffuse]!.Kind);
        Assert.True(grid.File.Edited);

        Assert.True(grid.Clear(SkinRegion.Face, SkinMap.Diffuse));
        Assert.False(grid.Clear(SkinRegion.Face, SkinMap.Diffuse));
        Assert.True(grid.IsEmpty);
    }

    // ---- characters ----

    [Fact]
    public void A_converted_skin_is_for_Base_Female_and_gets_VaMs_default_character_or_the_first_female_one()
    {
        var grid = NewGrid();
        grid.FillFromSend(Converted(), NoneMissing);
        Assert.Equal("Lexi", SkinCharacters.Default(grid.Filled, Known));
        Assert.Equal("Bess", SkinCharacters.Default(grid.Filled, [.. Known.Where(k => k.Character != "Lexi")])); // not Adam
        // Before the plugin has reported anything there is still a character that fits.
        Assert.Equal("Lexi", SkinCharacters.Default(grid.Filled, SkinCharacters.WithDefault([])));
        Assert.Same(Known, SkinCharacters.WithDefault(Known));

        var check = SkinCharacters.Check(grid.Filled, "Lexi", Known);
        Assert.Equal(SkinUvState.Match, check.State);
        Assert.Equal("Base Female", check.UvSet);
        Assert.Equal(["Adam", "Bess", "Lexi"], check.Matching);
    }

    [Fact]
    public void A_character_with_another_UV_set_is_a_mismatch_with_the_matching_characters_offered()
    {
        var grid = NewGrid();
        grid.FillFromSend(Converted(), NoneMissing);
        var check = SkinCharacters.Check(grid.Filled, "Female 3", Known);

        Assert.Equal(SkinUvState.Mismatch, check.State);
        Assert.True(check.IsProblem);
        Assert.Equal("Olympia", check.CharacterUvSet);
        Assert.Equal(["Adam", "Bess", "Lexi"], check.Matching);

        Assert.Equal(SkinUvState.CharacterUnknown, SkinCharacters.Check(grid.Filled, "Nobody", Known).State);
        Assert.Equal(SkinUvState.CharacterUnknown, SkinCharacters.Check(grid.Filled, "", Known).State);
    }

    [Fact]
    public void Maps_for_different_UV_sets_are_named()
    {
        var grid = NewGrid();
        grid.FillFromSend(Group(SkinTrayTools.Convert, "demo", ("face-diffuse", "f.png"), ("torso-diffuse", "t.png")), NoneMissing);
        var other = Group(SkinTrayTools.Cleanup, "look", ("limbs-diffuse", "l.png"));
        other.Character = "female 3"; // its look's character tells the UV set
        grid.Fill(other, NoneMissing);

        var check = SkinCharacters.Check(grid.Filled, "Lexi", Known);
        Assert.Equal(SkinUvState.Mixed, check.State);
        Assert.Equal("Base Female", check.UvSet);
        var odd = Assert.Single(check.Others);
        Assert.Equal("limbsDiffuseUrl", odd.Slot.Slot);
        Assert.Equal("Olympia", odd.UvSet);
    }

    [Fact]
    public void Maps_nothing_is_known_about_never_count_as_a_mismatch()
    {
        var grid = NewGrid();
        Assert.Equal(SkinUvState.NoMaps, SkinCharacters.Check(grid.Filled, "Lexi", Known).State);
        grid.PutFile(SkinRegion.Face, SkinMap.Diffuse, @"C:\mine\face.png");
        Assert.Equal(SkinUvState.MapsUnknown, SkinCharacters.Check(grid.Filled, "Female 3", Known).State);
        Assert.Equal("", SkinCharacters.Default(grid.Filled, Known));

        // The look named a character nothing is known about: still the best one to start with.
        var group = Group(SkinTrayTools.Brows, "look", ("face-normal", "n.png"));
        group.Character = "Somebody";
        grid.Fill(group, NoneMissing);
        Assert.Equal("Somebody", SkinCharacters.Default(grid.Filled, Known));

        // With converted maps beside them, only those are checked and the rest are counted.
        grid.Fill(Group(SkinTrayTools.Convert, "demo", ("torso-diffuse", "t.png")), NoneMissing);
        var check = SkinCharacters.Check(grid.Filled, "Lexi", Known);
        Assert.Equal(SkinUvState.Match, check.State);
        Assert.Equal(2, check.UnknownMaps);
    }

    // ---- the preset ----

    [Fact]
    public void The_grid_writes_its_slots_character_and_genital_blend_into_a_preset()
    {
        var grid = NewGrid();
        grid.FillFromSend(Group(SkinTrayTools.Convert, "demo", ("face-diffuse", "f.png"), ("torso-normal", "tn.png")), NoneMissing);
        grid.File.Character = "Lexi";
        grid.File.AutoBlendGenitalHueOffset = 0.25f;
        var preset = SkinPreset.Create("");
        grid.WriteTo(preset, e => "SELF:/Custom/Atom/Person/Textures/" + Path.GetFileName(e.Path));

        Assert.Equal("Lexi", preset.Character);
        Assert.Equal("SELF:/Custom/Atom/Person/Textures/f.png", preset.GetTextureUrl(SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("SELF:/Custom/Atom/Person/Textures/tn.png", preset.GetTextureUrl(SkinRegion.Torso, SkinMap.Normal));
        Assert.Null(preset.GetTextureUrl(SkinRegion.Limbs, SkinMap.Diffuse)); // reset by setUnlistedParamsToDefault
        // No genitals map: the blend's own settings, which start as VaM's defaults.
        Assert.False(preset.AutoBlendGenitalTextures);
        Assert.True(preset.AutoBlendGenitalSpecGlossNormalTextures);
        Assert.Equal(0.25f, preset.AutoBlendGenitalHueOffset);

        // Writing the same again changes nothing.
        var text = preset.ToJson();
        grid.WriteTo(preset, e => "SELF:/Custom/Atom/Person/Textures/" + Path.GetFileName(e.Path));
        Assert.Equal(text, preset.ToJson());
    }

    [Fact]
    public void Genitals_maps_in_their_slots_set_VaMs_auto_blend_off_and_emptying_them_gives_the_choice_back()
    {
        var grid = NewGrid();
        grid.File.AutoBlendGenitalTextures = true;
        grid.Fill(Group(SkinTrayTools.Genitals, "demo", ("genitals-diffuse", "gd.png")), NoneMissing);
        Assert.False(grid.AutoBlendTextures);
        Assert.True(grid.AutoBlendSurface); // no genitals S, G or N: the blend still makes those
        grid.Fill(Group(SkinTrayTools.Genitals, "demo", ("genitals-normal", "gn.png")), NoneMissing);
        Assert.False(grid.AutoBlendSurface);

        var preset = SkinPreset.Parse("""{ "storables" : [ { "id" : "textures", "autoBlendGenitalTextures" : "true", "autoBlendGenitalSpecGlossNormalTextures" : "true" } ] }""");
        grid.WriteTo(preset, e => e.Path);
        Assert.False(preset.AutoBlendGenitalTextures);
        Assert.False(preset.AutoBlendGenitalSpecGlossNormalTextures);

        grid.Clear(SkinRegion.Genitals, SkinMap.Diffuse);
        grid.Clear(SkinRegion.Genitals, SkinMap.Normal);
        Assert.True(grid.AutoBlendTextures);
        Assert.True(grid.AutoBlendSurface);
    }

    [Fact]
    public void Writing_over_an_existing_preset_empties_its_other_slots_and_keeps_the_rest()
    {
        var grid = NewGrid();
        grid.Fill(Group(SkinTrayTools.Cleanup, "x", ("face-diffuse", "f.png")), NoneMissing);
        var preset = SkinPreset.Parse("""
            { "setUnlistedParamsToDefault" : "true", "storables" : [ { "id" : "geometry", "character" : "Female 1" },
              { "id" : "skin", "Gloss" : "6.5", "renderQueue" : "2000" }, { "id" : "textures", "torsoDiffuseUrl" : "Old.Skin.1:/t.png" }, { "id" : "teeth", "Gloss" : "2" } ] }
            """);
        grid.WriteTo(preset, e => e.Path);

        Assert.Equal("", preset.GetTextureUrl(SkinRegion.Torso, SkinMap.Diffuse));
        Assert.Equal(@"C:\out\f.png", preset.GetTextureUrl(SkinRegion.Face, SkinMap.Diffuse));
        Assert.Equal("Female 1", preset.Character); // the grid has none, so the preset's stays
        Assert.Equal("6", preset.GetSkin(SkinPreset.Gloss)); // the sliders are the builder's own (T13-4)
        Assert.Equal("2000", preset.GetSkin("renderQueue"));
        Assert.Equal("2", preset.GetField("teeth", "Gloss"));

        // A preset that doesn't reset what it doesn't list gets every empty slot written out.
        var partial = SkinPreset.Parse("""{ "storables" : [ ] }""");
        grid.WriteTo(partial, e => e.Path);
        Assert.Equal("", partial.GetTextureUrl(SkinRegion.Limbs, SkinMap.Decal));
    }

    // ---- the file ----

    [Fact]
    public void The_work_in_progress_is_read_back_and_fields_of_a_newer_version_are_kept()
    {
        var path = _temp.Combine("data", SkinGridStore.FileName);
        var store = new SkinGridStore(path);
        Assert.Equal(DataFileLoadStatus.Missing, store.Load().Status);
        Assert.False(System.IO.File.Exists(path)); // loading writes nothing
        store.Grid.FillFromSend(Converted(), NoneMissing);
        store.Grid.File.Character = "Bess";
        store.Grid.File.CharacterChosen = true;
        store.Grid.File.AutoBlendGenitalTextures = true;
        store.Save();

        var again = new SkinGridStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, again.Load().Status);
        Assert.Equal(store.Grid.Filled.Select(s => (s.Slot, s.Path, s.Kind, s.Source, s.UvSet)), again.Grid.Filled.Select(s => (s.Slot, s.Path, s.Kind, s.Source, s.UvSet)));
        Assert.Equal("Bess", again.Grid.File.Character);
        Assert.True(again.Grid.File.CharacterChosen);
        Assert.True(again.Grid.File.AutoBlendGenitalTextures);
        Assert.False(again.Grid.File.Edited);

        System.IO.File.WriteAllText(path, """
            { "schemaVersion": 1, "sliders": { "Gloss": 6 }, "autoBlendGenitalHueOffset": 1e50, "character": null,
              "slots": [ null, { "slot": "faceDiffuseUrl", "path": "C:\\x\\f.png", "kind": null, "tint": 1 }, { "slot": "FaceDiffuseUrl", "path": "C:\\x\\second.png" }, { "slot": "noseDiffuseUrl", "path": "C:\\x\\n.png" }, { "slot": "torsoDiffuseUrl" } ] }
            """);
        again.Load();
        Assert.Equal("faceDiffuseUrl", Assert.Single(again.Grid.Filled).Slot);
        Assert.False(again.Grid.AutoBlendTextures); // VaM's defaults for fields that aren't there
        Assert.True(again.Grid.AutoBlendSurface);
        Assert.Equal(1f, again.Grid.File.AutoBlendGenitalHueOffset);
        Assert.True(again.Grid.Clear(SkinRegion.Face, SkinMap.Diffuse));
        Assert.Null(again.Grid[SkinRegion.Face, SkinMap.Diffuse]); // a second entry for the slot doesn't come up
        again.Grid.ClearAll();
        again.Save();
        var text = System.IO.File.ReadAllText(path);
        Assert.Contains("sliders", text);
        Assert.Contains("noseDiffuseUrl", text);
        Assert.DoesNotContain("faceDiffuseUrl", text);
    }

    [Fact]
    public void A_corrupt_file_falls_back_to_its_bak_or_an_empty_grid()
    {
        var path = _temp.Combine(SkinGridStore.FileName);
        var store = new SkinGridStore(path);
        store.Grid.FillFromSend(Converted(), NoneMissing);
        store.Save();
        store.Save();
        System.IO.File.WriteAllText(path, "{ not json");
        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, store.Load().Status);
        Assert.Equal(16, store.Grid.Filled.Count);

        System.IO.File.WriteAllText(path, "[");
        System.IO.File.WriteAllText(path + DataFile.BackupSuffix, "]");
        Assert.Equal(DataFileLoadStatus.Unreadable, store.Load().Status);
        Assert.True(store.Grid.IsEmpty);
    }

    [Fact]
    public void A_file_of_a_newer_schema_version_is_copied_before_it_is_used_and_its_fields_are_kept()
    {
        var path = _temp.Combine(SkinGridStore.FileName);
        const string newer = """{ "schemaVersion": 2, "edited": true, "layers": [ 1 ], "slots": [ { "slot": "faceDiffuseUrl", "path": "C:\\x\\f.png", "tint": 1 } ] }""";
        System.IO.File.WriteAllText(path, newer);
        var store = new SkinGridStore(path);
        var result = store.Load();
        Assert.Equal(DataFileLoadStatus.LoadedNewerVersion, result.Status);
        Assert.Equal(newer, System.IO.File.ReadAllText(result.PreservedFile!));
        Assert.Null(store.Grid.FillFromSend(Converted(), NoneMissing)); // the user's grid there stays theirs here
        store.Save();
        var text = System.IO.File.ReadAllText(path);
        Assert.Contains("layers", text);
        Assert.Contains("tint", text);
    }

    [Fact]
    public void Both_backups_hold_the_work_in_progress()
    {
        Assert.Contains(SkinGridStore.FileName, UpgradeBackup.Files);
        var data = _temp.Combine("VarManagerData");
        var store = new SkinGridStore(Path.Combine(data, SkinGridStore.FileName));
        store.Grid.FillFromSend(Converted(), NoneMissing);
        store.Save();
        Assert.Contains(SkinGridStore.FileName, DataBackup.FilesToBackUp(data));
    }
}
