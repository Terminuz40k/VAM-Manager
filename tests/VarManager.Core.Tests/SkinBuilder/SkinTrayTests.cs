using System.Text;
using VarManager.Core.Data;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.SkinBuilder;

/// <summary>
/// T13-2: the Skin Builder tray's file (schema version, atomic save with .bak, lenient load, corrupt
/// file kept aside) and how a run's outputs become tray entries (maps only, with their kinds).
/// </summary>
public class SkinTrayTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Png(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, [0x89, 0x50, 0x4E, 0x47]);
        return path;
    }

    // ---- what a map is ----

    [Theory]
    [InlineData("hana_face_D_3fa91c.png", "face-diffuse")]
    [InlineData("hana_torso_N_3fa91c.png", "torso-normal")]
    [InlineData("hana_limbs_S_3fa91c.png", "limbs-specular")]
    [InlineData("hana_limbs_G_3fa91c.png", "limbs-gloss")]
    [InlineData("genitals_D_3fa91c.png", "genitals-diffuse")]
    [InlineData("faceD_clean_3fa91c.png", "face-diffuse")]
    [InlineData("torsoD_tone_3fa91c.png", "torso-diffuse")]
    [InlineData("Hana_TorsoN_neckseam_3fa91c.png", "torso-normal")]
    [InlineData("skin_FACE_MU1_face_D_3fa91c.png", "makeup-face")]
    [InlineData("skin_FACE_MU1_face_detail_3fa91c.png", "makeup-detail")]
    [InlineData("skin_LIPS_Red_face_detail_3fa91c.png", "lip-detail")]
    [InlineData("skin_LIPS_Red_face_decal_3fa91c.png", "lip-decal")]
    [InlineData("skin_LIPS_Red_face_D_3fa91c.png", "lip-map")]
    [InlineData("hana_face_detail_3fa91c.png", "face-detail")]
    [InlineData("merged_face_detail_3fa91c.png", "face-detail-merged")]
    [InlineData("v4_merge_face_detail_3fa91c.png", "face-detail-merged")]
    [InlineData("skin_EYES_Blue_eyes_D_3fa91c.png", "eye")]
    [InlineData("hana_limbs_R_3fa91c.png", "other")]
    [InlineData("something_3fa91c.png", "other")]
    public void A_maps_kind_comes_from_its_name(string file, string kind) => Assert.Equal(kind, SkinTrayGather.Guess(file));

    [Fact]
    public void An_output_named_after_a_tools_input_is_that_inputs_kind_of_map()
    {
        // The input's own name says nothing (or says something misleading): the tool knows it is the torso normal.
        var hints = new[] { new SkinTrayHint("Hana_02", "torso", "normal"), new SkinTrayHint("Hana_02b", "face", "diffuse") };
        Assert.Equal("torso-normal", SkinTrayGather.Guess(@"C:\out\Hana_02_clean_3fa91c.png", hints));
        // The longest matching input wins.
        Assert.Equal("face-diffuse", SkinTrayGather.Guess(@"C:\out\Hana_02b_clean_3fa91c.png", hints));
        // A package entry as the input.
        Assert.Equal("Hana_02", SkinTrayGather.Stem(@"D:\AddonPackages\Kestrel.Hana.1.var:/Custom/Atom/Person/Textures/Hana_02.png"));
    }

    [Theory]
    [InlineData("hana_review_3fa91c.png")]
    [InlineData("hana_review_N_3fa91c.png")]
    [InlineData("face_clean_overlay_3fa91c.png")]
    [InlineData("face_clean_edit_3fa91c.png")]
    [InlineData("face_blemish_mask_3fa91c.png")]
    [InlineData("face_brow_L_3fa91c.png")]
    [InlineData("face_brow_density_3fa91c.png")]
    [InlineData("torsoD_donors_3fa91c.png")]
    [InlineData("neck-seam_strip_3fa91c.png")]
    [InlineData("merged_merge_review_3fa91c.png")]
    [InlineData("skin_FACE_MU1_face_detail_review_3fa91c.png")]
    [InlineData("job_3fa91c.json")]
    [InlineData("skin_set_3fa91c.txt")]
    public void Review_sheets_masks_and_reports_are_not_maps(string file) => Assert.False(SkinTrayGather.IsMap(file));

    [Theory]
    [InlineData("faceD_nobrow_3fa91c.png")]
    [InlineData("faceN_brows_3fa91c.png")]
    [InlineData("genitals_D_3fa91c.png")]
    [InlineData("hana_face_D_3fa91c.jpg")]
    public void Maps_are_maps(string file) => Assert.True(SkinTrayGather.IsMap(file));

    [Fact]
    public void A_body_swaps_report_names_its_final_maps_and_the_tone_steps_maps_are_left_out()
    {
        var folder = _temp.Combine("swap");
        var tone = Png(folder, "torsoD_tone_111111.png");
        var seam = Png(folder, "torsoD_tone_111111_neckseam_222222.png");
        var face = Png(folder, "faceD_neckseam_333333.png");
        var report = Path.Combine(folder, "body-swap_report_444444.json");
        File.WriteAllText(report, """
            { "schemaVersion": 1, "maps": {
                "face": { "diffuse": { "output": "faceD_neckseam_333333.png" } },
                "torso": { "diffuse": { "output": "torsoD_tone_111111_neckseam_222222.png" }, "normal": { "input": "x.var:/torsoN.png" } } } }
            """);

        var gathered = SkinTrayGather.FromRun(SkinTrayTools.BodySwap, "Hana", folder, [tone, seam, face, report]);

        Assert.Equal([(face, "face-diffuse"), (seam, "torso-diffuse")], gathered.Items.Select(i => (i.Path, i.Kind)));
        Assert.False(gathered.IsSet);
    }

    [Fact]
    public void A_merge_record_marks_its_output_as_a_merged_face_detail()
    {
        var folder = _temp.Combine("merge");
        var map = Png(folder, "lipsandmu_face_detail_aaaaaa.png");
        Png(folder, "lipsandmu_merge_review_bbbbbb.png");
        File.WriteAllText(Path.Combine(folder, "lipsandmu_merge_cccccc.json"),
            """{ "schemaVersion": 1, "kind": "faceDetail", "tile": "face", "output": "lipsandmu_face_detail_aaaaaa.png", "layers": [] }""");
        File.WriteAllText(Path.Combine(folder, "job_dddddd.json"), """{ "type": "merge-layers", "inputs": ["a.png", "b.png"], "parameters": { "name": "lipsandmu" } }""");

        var gathered = SkinTrayGather.FromFolder(folder)!;

        Assert.Equal(SkinTrayTools.MergeLayers, gathered.Tool);
        Assert.Equal("lipsandmu", gathered.Source);
        var item = Assert.Single(gathered.Items);
        Assert.Equal((map, SkinTrayKinds.FaceDetailMerged), (item.Path, item.Kind));
    }

    [Fact]
    public void A_set_jobs_folder_is_one_set_with_kinds_from_its_set_report()
    {
        var folder = _temp.Combine("set");
        var names = new[] { "skin_face_D_000001.png", "skin_torso_N_000002.png", "skin_X1_face_D_000003.png", "skin_X1_face_detail_000004.png",
            "skin_Red_face_D_000005.png", "skin_Red_face_detail_000006.png", "skin_Iris7_eyes_D_000007.png", "skin_review_000008.png" };
        foreach (var name in names)
            Png(folder, name);
        // Names that say nothing: only the set report knows X1 is a make-up face and Red a lip map.
        File.WriteAllText(Path.Combine(folder, "skin_set_00000a.txt"), """
            vmtex convert (set job): route v4 (Victoria 4), 2048 px, 4 file(s), 3 output set(s), name skin
            every file, its class (and how it was found) and its result:
              1. face.jpg
                 class:  diffuse:face (name (face))
                 result: converted: skin, tiles face (diffuse)
              2. X1.jpg
                 class:  makeup:face (layout (a full face tile))
                 result: converted: skin_X1, tiles face (diffuse); make-up detail map skin_X1_face_detail
              3. Red.jpg
                 class:  lips:face (layout (one small rectangle))
                 result: converted: skin_Red, tiles face (diffuse)
              4. Iris7.jpg
                 class:  eyes (layout (eye discs))
                 result: converted: skin_Iris7, the eye map
            4 of 4 file(s) converted; each output set's own report has its coverage.
            """);
        File.WriteAllText(Path.Combine(folder, "job_00000b.json"), """{ "type": "convert", "inputs": [], "parameters": { "route": "v4", "classes": ",,," } }""");

        var gathered = SkinTrayGather.FromFolder(folder)!;

        Assert.True(gathered.IsSet);
        Assert.Equal(SkinTrayTools.SetJob, gathered.Tool);
        Assert.Equal("skin", gathered.Source);
        var kinds = gathered.Items.ToDictionary(i => Path.GetFileName(i.Path), i => i.Kind);
        Assert.Equal(7, kinds.Count);
        Assert.Equal("face-diffuse", kinds["skin_face_D_000001.png"]);
        Assert.Equal("torso-normal", kinds["skin_torso_N_000002.png"]);
        Assert.Equal("makeup-face", kinds["skin_X1_face_D_000003.png"]);
        Assert.Equal("makeup-detail", kinds["skin_X1_face_detail_000004.png"]);
        Assert.Equal("lip-map", kinds["skin_Red_face_D_000005.png"]);
        Assert.Equal("lip-detail", kinds["skin_Red_face_detail_000006.png"]);
        Assert.Equal("eye", kinds["skin_Iris7_eyes_D_000007.png"]);
        // Tile maps first, in VaM's order.
        Assert.Equal(["skin_face_D_000001.png", "skin_torso_N_000002.png"], gathered.Items.Take(2).Select(i => Path.GetFileName(i.Path)));
    }

    [Fact]
    public void A_convert_runs_record_gives_the_kinds_of_files_named_after_their_sources()
    {
        var folder = _temp.Combine("named");
        // Names that mislead: a preview word, a torso that says face.
        var maps = new (string Set, string Kind, string Tile, string Map, string File, string Expected)[]
        {
            ("Ann", "skin", "face", "diffuse", "AnnPreview_000001.png", "face-diffuse"),
            ("Ann", "skin", "torso", "normal", "FaceToBody_N_000002.png", "torso-normal"),
            ("Bea", "skin", "torso", "normal", "FaceToBody_N_000002.png", "torso-normal"),
            ("Ann", "skin", "limbs", "roughness", "Arms_R_000003.png", "other"),
            ("X1", "makeup", "face", "diffuse", "X1_000004.png", "makeup-face"),
            ("X1", "makeup", "face", "detail", "X1_face_detail_000005.png", "makeup-detail"),
            ("Red", "lips", "face", "diffuse", "Red_000006.png", "lip-map"),
            ("Red", "lips", "face", "detail", "Red_face_detail_000007.png", "lip-detail"),
            ("Iris7", "eyes", "eyes", "diffuse", "Iris7_000008.png", "eye"),
        };
        foreach (var file in maps.Select(m => m.File).Append("Ann_review_000009.png").Distinct())
            Png(folder, file);
        var record = new ConvertRecord(maps.GroupBy(m => (m.Set, m.Kind)).Select(g => new ConvertRecordSet(g.Key.Set, g.Key.Kind,
            g.Select(m => new ConvertRecordMap(m.Tile, m.Map, m.File, [])).ToList())).ToList());
        File.WriteAllText(Path.Combine(folder, "pair_outputs_0a1b2c.json"), record.ToJson());

        var kinds = SkinTrayGather.FromFolder(folder)!.Items.ToDictionary(i => Path.GetFileName(i.Path), i => i.Kind);

        Assert.Equal(maps.Select(m => (m.File, m.Expected)).Distinct().Order(), kinds.Select(k => (k.Key, k.Value)).Order());
    }

    [Fact]
    public void An_old_and_a_new_run_in_one_folder_both_give_their_kinds_the_record_first()
    {
        var folder = _temp.Combine("mixed");
        foreach (var file in new[] { "skin_X1_face_D_000001.png", "X1_000002.png", "skin_X1_000003.png" })
            Png(folder, file);
        // The old run's set report knows skin_X1; by its names alone it would also claim the new run's lip map.
        File.WriteAllText(Path.Combine(folder, "skin_set_00000a.txt"), """
            vmtex convert (set job): route v4 (Victoria 4), 2048 px, 1 file(s), 1 output set(s), name skin
            every file, its class (and how it was found) and its result:
              1. X1.jpg
                 class:  makeup:face (layout (a full face tile))
                 result: converted: skin_X1, tiles face (diffuse)
            1 of 1 file(s) converted; each output set's own report has its coverage.
            """);
        File.WriteAllText(Path.Combine(folder, "new_outputs_0a1b2c.json"), new ConvertRecord([
            new("X1", ConvertRecord.Makeup, [new("face", "diffuse", "X1_000002.png", [])]),
            new("skin_X1", ConvertRecord.Lips, [new("face", "diffuse", "skin_X1_000003.png", [])])]).ToJson());

        var gathered = SkinTrayGather.FromFolder(folder)!;

        Assert.Null(gathered.Problem);
        var kinds = gathered.Items.ToDictionary(i => Path.GetFileName(i.Path), i => i.Kind);
        Assert.Equal("makeup-face", kinds["skin_X1_face_D_000001.png"]);
        Assert.Equal("makeup-face", kinds["X1_000002.png"]);
        Assert.Equal("lip-map", kinds["skin_X1_000003.png"]);

        // A damaged record: the maps still arrive, with a notice.
        File.WriteAllText(Path.Combine(folder, "new_outputs_0a1b2c.json"), "{ \"sets\": [");
        Assert.Equal(ConvertRecord.UnreadableText, SkinTrayGather.FromFolder(folder)!.Problem);
    }

    [Theory]
    [InlineData("pair_Ann,pair_Bea", "Ann,Bea")]
    [InlineData("AnnHead,AnnaHead", "AnnHead,AnnaHead")]
    [InlineData("skin,skin_Tan", "skin,skin_Tan")]
    [InlineData("skin", "skin")]
    public void Skins_are_named_without_the_start_they_share(string names, string expected)
    {
        var record = new ConvertRecord(names.Split(',').Select(n => new ConvertRecordSet(n, ConvertRecord.Skin, [])).ToList());
        Assert.Equal(expected.Split(','), record.SkinLabels());
        Assert.Equal(names.Contains(','), record.SeveralSkins() is not null);
    }

    [Fact]
    public void A_convert_record_reads_back_and_never_points_outside_its_folder()
    {
        var record = new ConvertRecord([new("Ann", ConvertRecord.Skin, [new("face", "diffuse", "AnnHeadA_000001.png", ["AnnHeadA.jpg"])])]);
        var found = ConvertRecord.Parse(record.ToJson())!.Find(@"C:\x\annheada_000001.png");
        Assert.Equal(("Ann", "face", "diffuse"), (found!.Value.Set.Name, found.Value.Map.Tile, found.Value.Map.Map));
        Assert.Equal(["AnnHeadA.jpg"], found.Value.Map.From);

        Assert.Null(ConvertRecord.Parse("not json"));
        Assert.Null(ConvertRecord.Parse("[]"));
        Assert.Null(ConvertRecord.Read(_temp.Combine("gone_outputs_000000.json")));
        var lenient = ConvertRecord.Parse("""{ "sets": [ 1, { "name": "a" }, { "name": "b", "kind": "skin", "maps": [ 2, { "tile": "face" }, { "tile": "face", "map": "diffuse", "file": "../up.png" }, ] }, ] }""")!;
        Assert.Empty(Assert.Single(lenient.Sets).Maps);
        Assert.True(ConvertRecord.IsRecord("a_outputs_0a1b2c.json"));
        Assert.False(ConvertRecord.IsRecord("job_0a1b2c.json"));
    }

    [Theory]
    [InlineData("hana_torso_decal_3fa91c.png")]
    [InlineData("hana_limbs_detail_3fa91c.png")]
    [InlineData("hana_genitals_decal_3fa91c.png")]
    public void A_detail_or_decal_of_another_zone_is_not_taken_for_a_face_one(string file) =>
        Assert.Equal(SkinTrayKinds.Other, SkinTrayGather.Guess(file));

    [Theory]
    [InlineData("""{ "type": "convert", "parameters": [1, 2] }""")]
    [InlineData("""{ "type": "convert", "parameters": "classes" }""")]
    [InlineData("""{ "type": 7, "parameters": { "name": 3, "classes": null } }""")]
    [InlineData("""[ "not", "an", "object" ]""")]
    [InlineData("""{ broken""")]
    [InlineData("")]
    public void A_malformed_or_unrelated_job_copy_never_breaks_Add_from_a_job_folder(string jobText)
    {
        var folder = _temp.Combine("odd");
        var map = Png(folder, "hana_face_D_aaaaaa.png");
        File.WriteAllText(Path.Combine(folder, "job_bbbbbb.json"), jobText);
        File.WriteAllText(Path.Combine(folder, "hana_merge_cccccc.json"), """{ "output": 5 }""");
        File.WriteAllText(Path.Combine(folder, "hana_report_dddddd.json"), """{ "slots": [ "x" ] }""");
        File.WriteAllText(Path.Combine(folder, "body-swap_report_eeeeee.json"), """{ "maps": "none" }""");

        var gathered = SkinTrayGather.FromFolder(folder)!;

        Assert.False(gathered.IsSet);
        Assert.Equal("odd", gathered.Source);
        var item = Assert.Single(gathered.Items);
        Assert.Equal((map, "face-diffuse"), (item.Path, item.Kind));
    }

    [Fact]
    public void A_record_that_names_its_output_by_path_is_read_by_its_file_name()
    {
        var folder = _temp.Combine("merge-path");
        var map = Png(folder, "lips_detail_aaaaaa.png");
        File.WriteAllText(Path.Combine(folder, "lips_merge_bbbbbb.json"),
            """{ "kind": "faceDetail", "output": "C:\\elsewhere\\lips_detail_aaaaaa.png" }""");

        var item = Assert.Single(SkinTrayGather.FromFolder(folder)!.Items);

        Assert.Equal((map, SkinTrayKinds.FaceDetailMerged), (item.Path, item.Kind));
    }

    [Fact]
    public void A_folder_without_maps_gives_nothing()
    {
        var folder = _temp.Combine("empty");
        Png(folder, "hana_review_000001.png");
        Assert.Null(SkinTrayGather.FromFolder(folder));
        Assert.Null(SkinTrayGather.FromFolder(_temp.Combine("not-there")));
    }

    [Fact]
    public void Every_kind_has_a_label_and_the_slot_it_goes_in()
    {
        Assert.Equal(16, SkinTrayKinds.TileMaps.Count);
        Assert.Equal("Face D", SkinTrayKinds.Label("face-diffuse"));
        Assert.Equal("Genitals N", SkinTrayKinds.Label("genitals-normal"));
        Assert.Equal(("torso", "gloss"), SkinTrayKinds.Slot("torso-gloss"));
        Assert.Equal(("face", "detail"), SkinTrayKinds.Slot(SkinTrayKinds.LipDetail));
        Assert.Equal(("face", "detail"), SkinTrayKinds.Slot(SkinTrayKinds.FaceDetailMerged));
        Assert.Equal(("face", "decal"), SkinTrayKinds.Slot(SkinTrayKinds.LipDecal));
        Assert.Equal(("face", "diffuse"), SkinTrayKinds.Slot(SkinTrayKinds.MakeupFace));
        Assert.Null(SkinTrayKinds.Slot(SkinTrayKinds.LipMap)); // black around the mouth: never a face diffuse
        Assert.Null(SkinTrayKinds.Slot(SkinTrayKinds.Eye));
        Assert.All(SkinTrayKinds.All, k => Assert.False(string.IsNullOrWhiteSpace(SkinTrayKinds.Label(k))));
        // A kind from a newer version shows as stored.
        Assert.Equal("eye-sclera", SkinTrayKinds.Label("eye-sclera"));
    }

    // ---- the file ----

    private static SkinTrayGroup Group(params string[] paths) => new()
    {
        Tool = SkinTrayTools.Convert,
        Source = "hana",
        Folder = @"C:\staging\convert\abc",
        Added = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero),
        Items = [.. paths.Select(p => new SkinTrayItem { Path = p, Kind = SkinTrayGather.Guess(p) })],
    };

    [Fact]
    public void The_tray_survives_a_reload_with_its_schema_version_and_a_bak()
    {
        var path = _temp.Combine(SkinTrayStore.FileName);
        var store = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Missing, store.Load().Status);
        Assert.False(File.Exists(path));

        store.Add(Group(@"C:\a\hana_face_D_000001.png", @"C:\a\hana_torso_D_000002.png"));
        store.Add(Group(@"C:\b\skin_FACE_MU1_face_detail_000003.png"));
        Assert.True(store.SetKind(store.Groups[1].Items[1].Id, "limbs-diffuse"));
        Assert.True(File.Exists(path + DataFile.BackupSuffix));
        Assert.Contains("\"schemaVersion\": 1", File.ReadAllText(path), StringComparison.OrdinalIgnoreCase);

        var again = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, again.Load().Status);
        Assert.Equal(2, again.Groups.Count);
        Assert.Equal("makeup-detail", again.Groups[0].Items.Single().Kind);
        Assert.Equal(["face-diffuse", "limbs-diffuse"], again.Groups[1].Items.Select(i => i.Kind));
        Assert.Equal("hana", again.Groups[1].Source);

        Assert.True(again.RemoveItem(again.Groups[0].Items[0].Id));
        Assert.Single(again.Groups); // the emptied group went too
        Assert.True(again.RemoveGroup(again.Groups[0].Id));
        var empty = new SkinTrayStore(path);
        empty.Load();
        Assert.Empty(empty.Groups);
    }

    [Fact]
    public void The_same_files_are_found_as_the_same_group()
    {
        var store = new SkinTrayStore(_temp.Combine(SkinTrayStore.FileName));
        store.Load();
        store.Add(Group(@"C:\a\x_face_D_000001.png", @"C:\a\x_torso_D_000002.png"));
        Assert.NotNull(store.FindSame([@"C:\a\x_torso_D_000002.png", @"C:\A\x_face_D_000001.png"]));
        Assert.Null(store.FindSame([@"C:\a\x_torso_D_000002.png"]));
    }

    [Fact]
    public void A_corrupt_tray_never_crashes_it_falls_back_to_the_bak_or_starts_empty_and_keeps_the_bad_file()
    {
        var path = _temp.Combine(SkinTrayStore.FileName);
        var store = new SkinTrayStore(path);
        store.Load();
        store.Add(Group(@"C:\a\x_face_D_000001.png"));
        store.Add(Group(@"C:\a\x_torso_D_000002.png"));

        File.WriteAllText(path, "{ this is not json");
        var fromBak = new SkinTrayStore(path);
        var result = fromBak.Load();
        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, result.Status);
        Assert.Single(fromBak.Groups); // the .bak holds the tray before the last save
        Assert.NotNull(result.PreservedFile);
        Assert.True(File.Exists(result.PreservedFile));

        File.WriteAllText(path, "[1, 2");
        File.WriteAllText(path + DataFile.BackupSuffix, "nope");
        var unreadable = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Unreadable, unreadable.Load().Status);
        Assert.Empty(unreadable.Groups);
    }

    [Fact]
    public void A_damaged_or_hand_edited_tray_loads_leniently()
    {
        var path = _temp.Combine(SkinTrayStore.FileName);
        File.WriteAllText(path, """
            {
              // comments and trailing commas are read
              "schemaVersion": 1,
              "groups": [
                null,
                { "tool": "convert", "items": [ null, { "path": "" }, { "path": "C:\\a\\x_face_D_000001.png", "kind": null }, ] },
                { "tool": "brows", "items": [] },
                { "tool": "future-tool", "source": "x", "items": [ { "id": "k", "path": "C:\\a\\y.png", "kind": "eye-sclera" } ], "newField": 3 },
              ],
            }
            """, Encoding.UTF8);
        var store = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Equal(2, store.Groups.Count);
        var first = store.Groups[0];
        Assert.False(string.IsNullOrEmpty(first.Id));
        Assert.Equal("other", Assert.Single(first.Items).Kind);
        Assert.Equal("eye-sclera", store.Groups[1].Items[0].Kind);
        Assert.Equal("future-tool", store.Groups[1].Tool);
    }

    [Fact]
    public void Missing_files_are_removed_only_when_asked()
    {
        var folder = _temp.Combine("m");
        var there = Png(folder, "x_face_D_000001.png");
        var store = new SkinTrayStore(_temp.Combine(SkinTrayStore.FileName));
        store.Load();
        store.Add(Group(there, Path.Combine(folder, "gone_torso_D_000002.png")));
        store.Add(Group(Path.Combine(folder, "gone_limbs_D_000003.png")));

        Assert.Equal(2, store.RemoveMissing(p => !File.Exists(p)));
        Assert.Equal(there, Assert.Single(Assert.Single(store.Groups).Items).Path);
    }
}
