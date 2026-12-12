using VarManager.Core.Data;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;
using VarManager.Core.Tests.SkinPresets;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.SkinBuilder;

/// <summary>
/// T13-4: every slider, color and choice writes its own preset field; a profile attached to a texture set loads
/// with it and never over the user's own changes; and the two files the sliders and profiles are kept in.
/// </summary>
public class SkinSlidersTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static SkinGrid NewGrid(string character = "Lexi") => new(new SkinGridFile { Character = character });

    private SkinProfileStore Store(bool load = true)
    {
        var store = new SkinProfileStore(_temp.Combine(SkinProfileStore.FileName));
        if (load)
            store.Load();
        return store;
    }

    private static string Url(SkinSlotEntry entry) => entry.Path;

    private static SkinPreset Written(SkinGrid grid)
    {
        var preset = SkinPreset.Create("");
        grid.WriteTo(preset, Url);
        return preset;
    }

    /// <summary>The skin storable's fields that differ between two presets, by name.</summary>
    private static List<string> Differences(SkinPreset a, SkinPreset b)
    {
        static Dictionary<string, string> Fields(SkinPreset preset) => preset.Storable("skin")!.Members.ToDictionary(m => m.Name,
            m => m.Value is VamJsonValue value ? value.Text : string.Join("/", ((VamJsonObject)m.Value).Members.Select(c => $"{c.Name}={((VamJsonValue)c.Value).Text}")));
        var (x, y) = (Fields(a), Fields(b));
        return [.. x.Keys.Union(y.Keys).Where(k => x.GetValueOrDefault(k) != y.GetValueOrDefault(k))];
    }

    private static SkinTrayGroup Set(string hash, string source = "demo", string folder = @"C:\out", string tool = SkinTrayTools.Convert) => new()
    {
        Id = Guid.NewGuid().ToString("N"), Tool = tool, Source = source,
        Items =
        [
            new SkinTrayItem { Id = "f", Kind = "face-diffuse", Path = $@"{folder}\{source}_face_D_{hash}1.png" },
            new SkinTrayItem { Id = "t", Kind = "torso-diffuse", Path = $@"{folder}\{source}_torso_D_{hash}2.png" },
        ],
    };

    // ---- every slider writes the right preset field ----

    private static readonly string[] Numbers =
    [
        "Specular Intensity", "Gloss", "Specular Fresnel", "Specular Texture Offset", "Gloss Texture Offset", "Diffuse Texture Offset",
        "Diffuse Bumpiness", "Specular Bumpiness", "Global Illumination Filter",
    ];

    public static TheoryData<string> NumberFields => new(Numbers);

    [Theory]
    [MemberData(nameof(NumberFields))]
    public void Each_numeric_slider_writes_its_own_field_and_no_other(string field)
    {
        var grid = NewGrid();
        var before = Written(grid);
        grid.Sliders.SetNumber(field, 0.347f);
        var after = Written(grid);

        Assert.Equal("0.347", after.GetField("skin", field));
        Assert.Equal([field], Differences(before, after));
    }

    [Theory]
    [InlineData("Skin Color")]
    [InlineData("Specular Color")]
    [InlineData("Subsurface Color")]
    public void Each_color_writes_its_own_field_as_exact_hsv(string field)
    {
        var grid = NewGrid();
        var before = Written(grid);
        grid.Sliders.SetColor(field, new HsvColor(0.06976748f, 0.1869566f, 0.9019608f));
        var after = Written(grid);

        var color = Assert.IsType<VamJsonObject>(after.Storable("skin")!.Find(field)!.Value);
        Assert.Equal("0.06976748", color.Text("h"));
        Assert.Equal("0.1869566", color.Text("s"));
        Assert.Equal("0.9019608", color.Text("v"));
        Assert.Equal([field], Differences(before, after));
    }

    [Theory]
    [InlineData("Lexi", SkinPreset.FaceChoice, "C", "Face")]
    [InlineData("Lexi", SkinPreset.NailsChoice, "Purple", "Nails")]
    [InlineData("Female 10", SkinPreset.NailsChoice, "Color 7", "Nails")]
    [InlineData("Tara", SkinPreset.NailsChoice, "Purple", "Nail")] // VaM's own name for it on this character
    public void Face_and_Nails_write_the_field_the_character_has(string character, string kind, string choice, string field)
    {
        var grid = NewGrid(character);
        var before = Written(grid);
        grid.Sliders.SetChoice(kind, choice);
        var after = Written(grid);

        Assert.Equal(choice, after.GetField("skin", field));
        Assert.Equal([field], Differences(before, after));
    }

    [Fact]
    public void There_are_no_other_sliders()
    {
        Assert.Equal(Numbers, SkinPreset.NumberFields);
        Assert.Equal(["Skin Color", "Specular Color", "Subsurface Color"], SkinPreset.ColorFields);
        Assert.Equal(["Face", "Nails"], SkinChoices.Kinds);
        var sliders = NewGrid().Sliders;
        Assert.Throws<ArgumentException>(() => sliders.SetNumber("renderQueue", 1));
        Assert.Throws<ArgumentException>(() => sliders.SetColor("Teeth Color", default));
        // Only the skin, textures and geometry storables are written: nothing for teeth, tongue, mouth or eyes.
        Assert.Equal(["geometry", "skin", "textures"], Written(NewGrid()).StorableIds);
    }

    [Fact]
    public void Writing_twice_or_over_the_same_values_changes_no_byte()
    {
        var grid = NewGrid();
        grid.Sliders.SetChoice(SkinPreset.FaceChoice, "B");
        var preset = Written(grid);
        var text = preset.ToJson();
        grid.WriteTo(preset, Url);
        Assert.Equal(text, preset.ToJson());

        // A preset that says the same in its own words ("6.0") isn't touched either.
        var worded = SkinPreset.Parse(text.Replace("\"Gloss\" : \"6\"", "\"Gloss\" : \"6.0\""));
        Assert.Equal("6.0", worded.GetField("skin", "Gloss"));
        var own = worded.ToJson();
        grid.WriteTo(worded, Url);
        Assert.Equal(own, worded.ToJson());
    }

    // ---- values outside the span ----

    [Fact]
    public void A_value_outside_the_span_is_kept_and_written_as_it_is()
    {
        var grid = NewGrid();
        grid.Sliders.Load(SkinProfiles.Find(SkinProfiles.BuiltIn, "kayla")!);
        Assert.Equal(1.464f, grid.Sliders.Number(SkinPreset.SpecularBumpiness));
        Assert.Equal("1.464", Written(grid).GetField("skin", "Specular Bumpiness"));

        grid.Sliders.SetNumber(SkinPreset.Gloss, -12.5f);
        Assert.Equal("-12.5", Written(grid).GetField("skin", "Gloss"));
        // Not a number: nothing a preset can hold.
        grid.Sliders.SetNumber(SkinPreset.Gloss, float.NaN);
        grid.Sliders.SetNumber(SkinPreset.Gloss, float.PositiveInfinity);
        Assert.Equal(-12.5f, grid.Sliders.Number(SkinPreset.Gloss));
    }

    // ---- Face and Nails ----

    [Fact]
    public void A_choice_the_character_doesnt_have_gives_its_default_and_counts_again_later()
    {
        var grid = NewGrid("Female 10");
        grid.Sliders.SetChoice(SkinPreset.FaceChoice, "Makeup 4");
        Assert.Equal("Makeup 4", Written(grid).Face);

        grid.File.Character = "Lexi"; // has Nude and A to D
        Assert.Null(Written(grid).Face);
        grid.File.Character = "Female 10";
        Assert.Equal("Makeup 4", Written(grid).Face);

        // Not a character this version knows: the choice is written as it is.
        grid.File.Character = "Somebody new";
        Assert.Equal("Makeup 4", Written(grid).Face);
    }

    [Fact]
    public void The_default_is_left_out_where_the_preset_resets_what_it_doesnt_list_and_named_where_it_doesnt()
    {
        var grid = NewGrid("Female 3"); // starts with Makeup 1
        var resets = SkinPreset.Create("");
        resets.Face = "Makeup 5";
        grid.WriteTo(resets, Url);
        Assert.Null(resets.Face);

        var keeps = SkinPreset.Create("");
        keeps.SetUnlistedParamsToDefault = null;
        grid.WriteTo(keeps, Url);
        Assert.Equal("Makeup 1", keeps.Face);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_characters_choice_and_nails_field_dont_stay_in_the_preset(bool resets)
    {
        var grid = NewGrid("Kayla");
        grid.Sliders.SetChoice(SkinPreset.FaceChoice, "Green");
        grid.Sliders.SetChoice(SkinPreset.NailsChoice, "Red");
        var preset = SkinPreset.Create("");
        preset.SetUnlistedParamsToDefault = resets;
        grid.WriteTo(preset, Url);
        preset.SetSkin("Nail polish", "kept"); // not a field this writes

        grid.File.Character = "Lexi"; // no Green face
        grid.WriteTo(preset, Url);
        Assert.Equal(resets ? null : "Nude", preset.Face);
        Assert.Equal("Red", preset.Nails);

        grid.File.Character = "Tara"; // her nails field is Nail
        grid.WriteTo(preset, Url);
        Assert.Null(preset.GetSkin("Nails"));
        Assert.Equal("Red", preset.GetSkin("Nail"));

        grid.File.Character = "Lexi";
        grid.WriteTo(preset, Url);
        Assert.Equal("Red", preset.GetSkin("Nails"));
        Assert.Null(preset.GetSkin("Nail"));

        grid.File.Character = "Female 1"; // no nails at all
        grid.WriteTo(preset, Url);
        Assert.Null(preset.GetSkin("Nails"));
        Assert.Null(preset.GetSkin("Nail"));
        Assert.Equal("kept", preset.GetSkin("Nail polish"));
    }

    [Fact]
    public void Every_characters_choices_are_complete()
    {
        Assert.Equal(45, SkinChoices.All.Count);
        Assert.Equal(45, SkinChoices.All.Select(c => c.Character).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (var list in SkinChoices.All.SelectMany(c => new[] { c.Face, c.Nails }).OfType<SkinChoiceList>())
        {
            Assert.Contains(list.Default, list.Choices);
            Assert.Equal(list.Choices.Count, list.Choices.Distinct().Count());
            Assert.Contains(list.Field, new[] { "Face", "Nails", "Nail" });
        }
        Assert.Equal(["Nude", "A", "B", "C", "D"], SkinChoices.For("lexi", SkinPreset.FaceChoice)!.Choices);
        Assert.Null(SkinChoices.For("Female 1", SkinPreset.NailsChoice));
    }

    // ---- colors ----

    [Theory]
    [InlineData("lexi", "FFE3E3", "E1EDFF", "FFBFBF")]
    [InlineData("kayla", "FFFFFF", "FFEDE3", "E6CDBB")]
    public void Hex_shows_what_VaMs_menu_shows_and_the_same_code_typed_back_changes_nothing(string id, params string[] hex)
    {
        var profile = SkinProfiles.Find(SkinProfiles.BuiltIn, id)!;
        foreach (var (field, expected) in SkinPreset.ColorFields.Zip(hex))
        {
            var color = profile.Colors[field];
            Assert.Equal(expected, SkinColors.ToHex(color));
            Assert.Equal(color, SkinColors.FromHex("#" + expected.ToLowerInvariant(), color));
        }
    }

    [Fact]
    public void A_typed_hex_code_becomes_the_color_it_names()
    {
        foreach (var hex in new[] { "FF0000", "00FF00", "0000FF", "FF00FF", "123456", "C08A6F", "000000", "808080", "FEFFFE" })
            Assert.Equal(hex, SkinColors.ToHex(SkinColors.FromHex(hex, new HsvColor(0.3f, 0.2f, 0.1f))!.Value));
        Assert.Equal("AABBCC", SkinColors.ToHex(SkinColors.FromHex(" #abc ", default)!.Value));
        // A grey has no hue of its own: the picker keeps the one it had.
        Assert.Equal(0.3f, SkinColors.FromHex("808080", new HsvColor(0.3f, 0.2f, 0.1f))!.Value.H);
        foreach (var bad in new[] { null, "", "12", "12345", "GGGGGG", "1234567" })
            Assert.Null(SkinColors.FromHex(bad, default));
    }

    // ---- a profile attached to a set loads with it ----

    [Fact]
    public void A_profile_attached_to_a_set_loads_with_it_also_after_a_restart_and_a_new_send()
    {
        var store = Store();
        var grid = NewGrid();
        grid.Sliders.SetNumber(SkinPreset.Gloss, 7.25f);
        grid.Sliders.SetChoice(SkinPreset.FaceChoice, "D");
        var mine = store.Add("Mine", grid.Sliders);
        store.Attach(mine, SkinSetIdentity.Of(Set("0000a"))!);

        // Another day: the same run sent again, from another folder, into a fresh grid.
        var again = NewGrid();
        var load = again.Sliders.LoadAttached(Store(), SkinSetIdentity.Of(Set("0000a", folder: @"D:\elsewhere")));
        Assert.True(load!.Loaded);
        Assert.Equal("Mine", load.Profile.Name);
        Assert.Equal(7.25f, again.Sliders.Number(SkinPreset.Gloss));
        Assert.Equal("D", Written(again).Face);
        Assert.False(again.Sliders.IsChanged(load.Profile));

        // Already loaded: nothing to say. Another set: nothing attached.
        Assert.Null(again.Sliders.LoadAttached(store, SkinSetIdentity.Of(Set("0000a"))));
        Assert.Null(again.Sliders.LoadAttached(store, SkinSetIdentity.Of(Set("0000b", "other"))));
        Assert.Null(again.Sliders.LoadAttached(store, null));
    }

    [Fact]
    public void Sliders_changed_by_hand_are_kept_when_a_set_brings_a_profile()
    {
        var store = Store();
        var kayla = store.Find("kayla")!;
        var set = SkinSetIdentity.Of(Set("0000a"))!;
        store.Attach(kayla, set);
        var grid = NewGrid();
        grid.Sliders.SetColor(SkinPreset.SkinColor, new HsvColor(0.1f, 0.2f, 0.3f));

        var load = grid.Sliders.LoadAttached(store, set);
        Assert.False(load!.Loaded);
        Assert.Same(kayla, load.Profile);
        Assert.Equal(new HsvColor(0.1f, 0.2f, 0.3f), grid.Sliders.Color(SkinPreset.SkinColor));

        // Saved in a profile, nothing is lost any more: the set's own loads.
        store.Add("Kept", grid.Sliders);
        Assert.True(grid.Sliders.LoadAttached(store, set)!.Loaded);
        Assert.Equal(1.464f, grid.Sliders.Number(SkinPreset.SpecularBumpiness));

        // So do a choice, and sliders whose profile was deleted: no profile has them.
        grid.Sliders.SetChoice(SkinPreset.NailsChoice, "Red");
        Assert.True(grid.Sliders.IsChanged(kayla));
        grid.Sliders.Load(store.All[2]);
        store.Delete(store.All[2]);
        Assert.True(grid.Sliders.IsChanged(store.Find(grid.Sliders.Settings.ProfileId)));
        Assert.False(grid.Sliders.LoadAttached(store, set)!.Loaded);
    }

    // ---- which set is the same set ----

    [Fact]
    public void A_set_is_known_by_its_torso_map_wherever_it_lies()
    {
        var set = SkinSetIdentity.Of(Set("0000a"))!;
        Assert.Equal("demo_torso_D_0000a2.png", set.Map);
        Assert.Equal("Convert · demo", set.Source);
        Assert.Equal(set, SkinSetIdentity.Of(Set("0000a", folder: @"D:\elsewhere")));

        // The slots give the same answer as the send, also with a make-up face in the face slot.
        var grid = NewGrid();
        grid.FillFromSend(Set("0000a"), _ => false);
        grid.PutFile(SkinRegion.Face, SkinMap.Diffuse, @"C:\makeup.png");
        Assert.Equal(set, SkinSetIdentity.Of(grid));

        Assert.Null(SkinSetIdentity.Of(NewGrid()));
        Assert.Null(SkinSetIdentity.Of(new SkinTrayGroup { Tool = SkinTrayTools.Convert, Items = [new SkinTrayItem { Kind = SkinTrayKinds.Eye, Path = @"C:\eye_0000a1.png" }] }));
    }

    [Fact]
    public void A_map_without_a_content_hash_counts_by_its_whole_path()
    {
        var grid = NewGrid();
        grid.PutFile(SkinRegion.Torso, SkinMap.Diffuse, @"C:\one\torso.png");
        var one = SkinSetIdentity.Of(grid)!;
        Assert.Equal(@"C:\one\torso.png", one.Map);
        Assert.Equal("torso.png", one.Label);
        Assert.Equal("", one.Source);
        var store = Store();
        store.Attach(store.Find("kayla")!, one);

        // Another look's torso.png isn't the same set; nor is a word of the letters a to f a hash.
        grid.PutFile(SkinRegion.Torso, SkinMap.Diffuse, @"C:\two\torso.png");
        Assert.Null(store.AttachedTo(SkinSetIdentity.Of(grid)));
        grid.PutFile(SkinRegion.Torso, SkinMap.Diffuse, @"C:\two\torso_facade.png");
        Assert.Equal(@"C:\two\torso_facade.png", SkinSetIdentity.Of(grid)!.Map);
    }

    [Fact]
    public void A_set_made_again_with_other_settings_is_known_by_its_label_unless_its_maps_have_their_own_profile()
    {
        var store = Store();
        var (first, second) = (SkinSetIdentity.Of(Set("0000a"))!, SkinSetIdentity.Of(Set("0000b"))!);
        store.Attach(store.Find("kayla")!, first);
        Assert.Equal("kayla", store.AttachedTo(second)?.Id);

        store.Attach(store.Find("lexi")!, second);
        Assert.Equal("lexi", store.AttachedTo(second)?.Id);
        Assert.Equal("kayla", store.AttachedTo(first)?.Id);
        // Attaching replaces; the same name from another tool is another set.
        store.Attach(store.Find("kayla")!, second);
        Assert.Equal("kayla", store.AttachedTo(second)?.Id);
        Assert.Equal(2, store.AttachedCount(store.Find("kayla")!));
        Assert.Null(store.AttachedTo(SkinSetIdentity.Of(Set("0000c", tool: SkinTrayTools.Cleanup))));

        Assert.True(store.Detach(second));
        Assert.Null(store.AttachedTo(second));
        Assert.False(store.Detach(second));
        Assert.Equal("kayla", store.AttachedTo(first)?.Id); // the other set keeps its own
    }

    [Fact]
    public void Detaching_holds_for_that_set_alone_also_where_only_its_label_gave_the_profile()
    {
        var store = Store();
        var (first, second, third) = (SkinSetIdentity.Of(Set("0000a"))!, SkinSetIdentity.Of(Set("0000b"))!, SkinSetIdentity.Of(Set("0000c"))!);
        store.Attach(store.Find("kayla")!, first);
        Assert.True(store.Detach(second)); // it had the first one's, by the label

        store = Store();
        Assert.Null(store.AttachedTo(second));
        Assert.Equal("kayla", store.AttachedTo(first)?.Id);
        Assert.Equal("kayla", store.AttachedTo(third)?.Id);
        Assert.Equal(1, store.AttachedCount(store.Find("kayla")!));

        // A profile attached to a set of that name later doesn't bring one back either; attaching does.
        store.Detach(first);
        store.Attach(store.Find("lexi")!, third);
        Assert.Null(store.AttachedTo(first));
        store.Attach(store.Find("kayla")!, second);
        Assert.Equal("kayla", Store().AttachedTo(second)?.Id);
    }

    // ---- profiles ----

    [Fact]
    public void Own_profiles_can_be_saved_renamed_overwritten_and_deleted()
    {
        var store = Store();
        var grid = NewGrid();
        grid.Sliders.SetNumber(SkinPreset.Gloss, 3);
        var mine = store.Add("  Mine ", grid.Sliders);
        Assert.Equal("Mine", mine.Name);
        Assert.Equal(mine.Id, grid.Sliders.Settings.ProfileId);
        Assert.Equal(["Lexi (VaM default)", "Kayla", "Mine"], store.All.Select(p => p.Name));

        store.Rename(mine, "Yours");
        grid.Sliders.SetNumber(SkinPreset.Gloss, 4);
        store.Overwrite(mine, grid.Sliders);
        store.Attach(mine, SkinSetIdentity.Of(Set("0000a"))!);
        var reloaded = Store();
        Assert.Equal("Yours", reloaded.All[2].Name);
        Assert.Equal(4, reloaded.All[2].Sliders[SkinPreset.Gloss]);
        Assert.Equal(1, reloaded.AttachedCount(reloaded.All[2]));

        reloaded.Delete(reloaded.All[2]);
        Assert.Equal(2, Store().All.Count);
        Assert.Null(Store().AttachedTo(SkinSetIdentity.Of(Set("0000a"))));
        Assert.DoesNotContain("demo", File.ReadAllText(reloaded.FilePath));
    }

    [Fact]
    public void Built_in_profiles_cant_be_changed_and_names_are_unique()
    {
        var store = Store();
        var sliders = NewGrid().Sliders;
        var kayla = store.Find("KAYLA")!;
        Assert.True(store.IsBuiltIn(kayla));
        Assert.Throws<InvalidOperationException>(() => store.Overwrite(kayla, sliders));
        Assert.Throws<InvalidOperationException>(() => store.Rename(kayla, "x"));
        Assert.Throws<InvalidOperationException>(() => store.Delete(kayla));
        Assert.Throws<ArgumentException>(() => store.Add("kayla", sliders));
        Assert.Throws<ArgumentException>(() => store.Add(" ", sliders));
        Assert.Throws<ArgumentException>(() => store.Add(new string('x', SkinProfileStore.MaxNameLength + 1), sliders));
        var mine = store.Add("Mine", sliders);
        Assert.Contains("already", store.NameProblem("MINE"));
        Assert.Null(store.NameProblem("MINE", mine));
        Assert.Equal(1.464f, SkinProfiles.Find(SkinProfiles.BuiltIn, "kayla")!.Sliders[SkinPreset.SpecularBumpiness]);
    }

    [Fact]
    public void A_profile_made_from_a_preset_has_its_choices_and_puts_them_back()
    {
        var source = SkinPreset.Create("Tara");
        source.SetSkin("Nail", "Red");
        source.SetSkin("Face", "Pink");
        var profile = SkinProfile.FromPreset(source, "x", "X");
        Assert.Equal(new Dictionary<string, string> { ["Face"] = "Pink", ["Nails"] = "Red" }, profile.Choices);

        var target = SkinPreset.Create("Lexi"); // no Pink face, but Red nails
        profile.ApplyTo(target);
        Assert.Null(target.Face);
        Assert.Equal("Red", target.Nails);
    }

    // ---- files ----

    [Fact]
    public void The_sliders_survive_a_restart_exactly()
    {
        var path = _temp.Combine(SkinGridStore.FileName);
        var store = new SkinGridStore(path);
        store.Load();
        store.Grid.Sliders.Load(SkinProfiles.Find(SkinProfiles.BuiltIn, "kayla")!);
        store.Grid.Sliders.SetNumber(SkinPreset.Gloss, 6.1234567f);
        store.Grid.Sliders.SetChoice(SkinPreset.NailsChoice, "Green");
        store.Save();

        var again = new SkinGridStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, again.Load().Status);
        Assert.Equal(6.1234567f, again.Grid.Sliders.Number(SkinPreset.Gloss));
        Assert.Equal(1.464f, again.Grid.Sliders.Number(SkinPreset.SpecularBumpiness));
        Assert.Equal(new HsvColor(0.06976748f, 0.1869566f, 0.9019608f), again.Grid.Sliders.Color(SkinPreset.SubsurfaceColor));
        Assert.Equal("Green", again.Grid.Sliders.Choice(SkinPreset.NailsChoice));
        Assert.Equal("kayla", again.Grid.Sliders.Settings.ProfileId);
    }

    [Fact]
    public void A_file_from_before_the_sliders_or_with_damaged_ones_loads_with_VaMs_defaults()
    {
        var path = _temp.Combine(SkinGridStore.FileName);
        File.WriteAllText(path, """{ "schemaVersion": 1, "character": "Kayla", "slots": [ { "slot": "faceDiffuseUrl", "path": "C:\\x.png" } ] }""");
        var store = new SkinGridStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Single(store.Grid.Filled);
        Assert.False(store.Grid.Sliders.IsChanged(SkinProfiles.VamDefault));

        File.WriteAllText(path, """
            { "schemaVersion": 1, "sliders": { "profileId": null, "sliders": { "Gloss": 1e99, "Specular Intensity": 3, "Later Slider": 2 },
              "colors": { "Skin Color": { "h": 1e99, "s": 0, "v": 0 } }, "choices": null, "fromLater": 5 } }
            """);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Equal(6, store.Grid.Sliders.Number(SkinPreset.Gloss));
        Assert.Equal(3, store.Grid.Sliders.Number(SkinPreset.SpecularIntensity));
        Assert.Equal(SkinProfiles.VamDefault.Colors[SkinPreset.SkinColor], store.Grid.Sliders.Color(SkinPreset.SkinColor));
        store.Save();
        var text = File.ReadAllText(path);
        Assert.Contains("Later Slider", text); // a newer version's fields are kept
        Assert.Contains("fromLater", text);
    }

    [Fact]
    public void A_missing_or_corrupt_profiles_file_never_loses_the_built_in_ones_or_the_backup()
    {
        var store = Store(load: false);
        Assert.Equal(DataFileLoadStatus.Missing, store.Load().Status);
        Assert.Equal(2, store.All.Count);
        Assert.False(File.Exists(store.FilePath));

        var sliders = NewGrid().Sliders;
        store.Add("One", sliders);
        store.Add("Two", sliders);
        File.WriteAllText(store.FilePath, "{ broken");
        var fromBackup = Store(load: false);
        var result = fromBackup.Load();
        Assert.Equal(DataFileLoadStatus.LoadedFromBackup, result.Status);
        Assert.Equal(["One"], fromBackup.All.Skip(2).Select(p => p.Name));

        File.WriteAllText(store.FilePath, "{ broken");
        File.WriteAllText(store.FilePath + DataFile.BackupSuffix, "{ broken too");
        var empty = Store(load: false);
        Assert.Equal(DataFileLoadStatus.Unreadable, empty.Load().Status);
        Assert.Equal(2, empty.All.Count);
        Assert.Contains(Directory.GetFiles(_temp.Combine()), f => File.ReadAllText(f) == "{ broken"); // kept aside
    }

    [Fact]
    public void A_hand_edited_profiles_file_loads_what_it_can()
    {
        File.WriteAllText(_temp.Combine(SkinProfileStore.FileName), """
            { "schemaVersion": 1, "profiles": [ null, { "id": "kayla", "name": "Impostor", "sliders": { "Gloss": "3" } }, { "name": null, "colors": null } ],
              "attachments": [ null, { "profileId": "gone", "map": "a_0000a2.png" }, { "profileId": "kayla" } ], "later": true }
            """);
        var store = Store();
        Assert.Equal(["Impostor", "Unnamed profile"], store.All.Skip(2).Select(p => p.Name));
        Assert.Equal("Kayla", store.Find("kayla")!.Name);
        Assert.Null(store.AttachedTo(new SkinSetIdentity("a_0000a2.png", "")));
        store.Rename(store.All[2], "Mine");
        Assert.Contains("\"later\": true", File.ReadAllText(store.FilePath));
    }

    [Fact]
    public void One_bad_value_in_the_profiles_file_costs_only_that_value()
    {
        var text = """
            { "schemaVersion": 1, "profiles": [
                { "id": "a", "name": "A", "sliders": { "Gloss": null, "Specular Intensity": 3, "Specular Fresnel": "much" },
                  "colors": { "Skin Color": { "h": null, "s": 0, "v": 1 }, "Specular Color": { "h": 0.5, "s": 0.25, "v": 1 }, "Subsurface Color": 7 }, "choices": { "Face": 5, "Nails": "Red" } },
                { "id": "b", "name": "B", "sliders": "none", "colors": null, "choices": [] }, { "id": { }, "name": "C" }, { "id": "d", "name": "D" } ],
              "attachments": [ { "profileId": "a", "map": "x_0000a2.png", "added": "yesterday" }, { "profileId": "b", "map": "y_0000a2.png", "source": null } ] }
            """;
        var path = _temp.Combine(SkinProfileStore.FileName);
        File.WriteAllText(path, text);
        var store = Store(load: false);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Equal(["A", "B", "D"], store.All.Skip(2).Select(p => p.Name));

        var a = store.Find("a")!;
        Assert.Equal(6, a.Sliders[SkinPreset.Gloss]);
        Assert.Equal(3, a.Sliders[SkinPreset.SpecularIntensity]);
        Assert.Equal(0.8f, a.Sliders["Specular Fresnel"]);
        Assert.Equal(SkinProfiles.VamDefault.Colors[SkinPreset.SkinColor], a.Colors[SkinPreset.SkinColor]);
        Assert.Equal(new HsvColor(0.5f, 0.25f, 1), a.Colors[SkinPreset.SpecularColor]);
        Assert.Equal(new Dictionary<string, string> { ["Nails"] = "Red" }, a.Choices);
        Assert.Equal("b", store.AttachedTo(new SkinSetIdentity("y_0000a2.png", ""))?.Id);

        // What couldn't be read is kept in a copy beside the file before a save drops it.
        Assert.True(store.Repaired);
        store.Rename(a, "A2");
        Assert.Contains(Directory.GetFiles(_temp.Combine()), f => f != path && !f.EndsWith(".bak") && File.ReadAllText(f) == text);
        Assert.False(Store().Repaired);
    }

    [Fact]
    public void One_bad_slider_in_the_saved_work_costs_only_that_slider()
    {
        var path = _temp.Combine(SkinGridStore.FileName);
        File.WriteAllText(path, """
            { "schemaVersion": 1, "slots": [ { "slot": "faceDiffuseUrl", "path": "C:\\x.png" } ], "sliders": { "sliders": { "Gloss": null, "Specular Intensity": 3 }, "colors": { "Skin Color": null }, "choices": { "Face": null } } }
            """);
        var store = new SkinGridStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Single(store.Grid.Filled);
        Assert.Equal(6, store.Grid.Sliders.Number(SkinPreset.Gloss));
        Assert.Equal(3, store.Grid.Sliders.Number(SkinPreset.SpecularIntensity));
    }

    [Fact]
    public void The_profiles_are_in_both_backups()
    {
        Assert.Contains(SkinProfileStore.FileName, UpgradeBackup.Files);
        Store().Add("Mine", NewGrid().Sliders);
        Assert.Contains(SkinProfileStore.FileName, DataBackup.FilesToBackUp(_temp.Combine()));
    }

    /// <summary>The shipped Face and Nails choices against the presets of a real VaM install (VM_VAM_ROOT, read-only).</summary>
    [VamRootFact]
    public void The_installs_skin_presets_use_choices_the_list_has()
    {
        var folder = Path.Combine(VamRootFactAttribute.Root!, "Custom", "Atom", "Person", "Skin");
        var checkedChoices = 0;
        foreach (var file in Directory.EnumerateFiles(folder, "*.vap", SearchOption.AllDirectories))
        {
            var preset = SkinPreset.Load(file);
            foreach (var kind in SkinChoices.Kinds)
            {
                if (preset.GetSkin(SkinChoices.FieldFor(preset.Character, kind)) is not { } choice || SkinChoices.For(preset.Character) is null)
                    continue;
                Assert.Equal(choice, SkinChoices.Effective(preset.Character, kind, choice));
                checkedChoices++;
            }
        }
        Assert.True(checkedChoices > 0);
    }
}
