using System.Reflection;
using System.Windows;
using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T13-3 acceptance on the Skin Builder tab: a converted set fills the grid by itself, and a UV set mismatch
/// is shown with the matching characters offered. Also changing slots (menu, file, drop), missing files,
/// the genital blend and a restart.
/// </summary>
public class SkinGridViewModelTests : IDisposable
{
    private readonly List<StudioFixture> _fixtures = [];
    private IReadOnlyList<CharacterUvSet> _characters =
    [
        new CharacterUvSet { Character = "Bess", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Lexi", UvSet = "UV: Base Female", Gender = "female" },
        new CharacterUvSet { Character = "Female 1", UvSet = "UV: Olympia", Gender = "female" },
        new CharacterUvSet { Character = "Female 3", UvSet = "UV: Olympia", Gender = "female" },
    ];

    private string? _pick;

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private StudioFixture Fixture(JobRegistry? registry = null)
    {
        var fixture = new StudioFixture(registry: registry, pickFile: (_, _) => _pick, characters: () => _characters);
        _fixtures.Add(fixture);
        fixture.Studio.SelectedPage = fixture.Studio.SkinBuilder;
        return fixture;
    }

    /// <summary>The studio after a restart over the same data folder.</summary>
    private SkinBuilderViewModel Restart(StudioFixture fixture)
    {
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: StudioWork.Inline, characters: () => _characters);
        studio.SelectedPage = studio.SkinBuilder;
        return studio.SkinBuilder;
    }

    private static SkinSlotViewModel Slot(SkinBuilderViewModel tab, SkinRegion region, SkinMap map) => tab.Grid.Slots.Single(s => s.Region == region && s.Map == map);

    private static SkinPreset Written(SkinBuilderViewModel tab)
    {
        var preset = SkinPreset.Create("");
        tab.Grid.Model.WriteTo(preset, e => e.Path);
        return preset;
    }

    [Fact]
    public async Task A_converted_set_sent_from_Convert_fills_the_grid_with_a_character_that_fits()
    {
        var fixture = Fixture(new JobRegistry().Register(new SkinBuilderTrayTests.FakeMaps("convert",
            "V4 Skin_face_D", "V4 Skin_face_N", "V4 Skin_torso_D", "V4 Skin_torso_N", "V4 Skin_limbs_D", "V4 Skin_limbs_N", "V4 Skin_genitals_D", "V4 Skin_review")));
        var tab = fixture.Studio.SkinBuilder;
        Assert.Equal("0 of 24 slots filled", tab.Grid.SummaryText);
        Assert.Equal(["Face", "Torso", "Limbs", "Genitals"], tab.Grid.Rows.Select(r => r.Title));
        Assert.All(tab.Grid.Rows, r => Assert.Equal(["Diffuse", "Specular", "Gloss", "Normal", "Detail", "Decal"], r.Slots.Select(s => s.Map.ToString())));

        var convert = TextureStudioJobTests.Arrange(fixture, "convert", "v4");
        await convert.RunAsync().WaitAsync(TextureStudioRunTests.Limit);
        convert.SendToSkinBuilderCommand.Execute(null);

        Assert.Equal("7 of 24 slots filled", tab.Grid.SummaryText);
        Assert.StartsWith("V4 Skin_face_D", Slot(tab, SkinRegion.Face, SkinMap.Diffuse).FileName);
        Assert.StartsWith("V4 Skin_limbs_N", Slot(tab, SkinRegion.Limbs, SkinMap.Normal).FileName);
        Assert.NotNull(Slot(tab, SkinRegion.Face, SkinMap.Diffuse).Thumbnail);
        Assert.True(Slot(tab, SkinRegion.Face, SkinMap.Detail).IsEmpty);
        Assert.Contains("7 slots of the grid were filled", tab.Notice);
        Assert.Contains("filled", convert.SendNotice);

        Assert.Equal("Lexi", tab.Grid.SelectedCharacter!.Name);
        Assert.Equal(["Bess", "Lexi"], tab.Grid.Characters.Select(c => c.Label)); // only those that fit
        Assert.False(tab.Grid.HasUvProblem);
        var preset = Written(tab);
        Assert.Equal("Lexi", preset.Character);
        Assert.Equal(Slot(tab, SkinRegion.Torso, SkinMap.Diffuse).Entry!.Path, preset.GetTextureUrl(SkinRegion.Torso, SkinMap.Diffuse));
        Assert.False(preset.AutoBlendGenitalTextures);
    }

    [Fact]
    public void A_set_job_folder_fills_the_grid_and_the_slot_offers_the_other_faces()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));

        Assert.Equal("4 of 24 slots filled", tab.Grid.SummaryText); // face D and N, torso D, limbs D
        var face = Slot(tab, SkinRegion.Face, SkinMap.Diffuse);
        Assert.Equal("skin_face_D_000001.png", face.FileName);
        var choices = face.Choices();
        Assert.Equal(["Set job · skin", "Face D: skin_face_D_000001.png", "Makeup face: skin_FACE_MU1_face_D_000006.png",
            "Lip map (face): skin_LIPS_Red_face_D_000009.png", "Pick a file…", "Empty this slot"], choices.Select(c => c.Label));
        Assert.Null(choices[0].Command); // a heading

        choices[2].Command!.Execute(null);
        Assert.Equal("skin_FACE_MU1_face_D_000006.png", face.FileName);
        Assert.Contains("Makeup face", face.ToolTip);
        Assert.Equal(["Set job · skin", "Makeup detail: skin_FACE_MU1_face_detail_000007.png", "Pick a file…", "Empty this slot"],
            Slot(tab, SkinRegion.Face, SkinMap.Detail).Choices().Select(c => c.Label));

        // The user's own choice now: another set waits for Fill grid.
        var other = SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "other"));
        tab.AddFolder(other);
        Assert.Equal("skin_FACE_MU1_face_D_000006.png", face.FileName);
        Assert.Contains("press Fill grid", tab.Notice);
        tab.Groups[0].FillGridCommand.Execute(null);
        Assert.Equal(Path.Combine(other, "skin_face_D_000001.png"), face.Entry!.Path);
        Assert.StartsWith("Filled 4 slots from Set job", tab.Grid.Notice);
    }

    [Fact]
    public void A_UV_mismatch_is_shown_with_the_matching_characters_offered()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        // A look on an Olympia character, and the user picks that character by hand.
        var own = Directory.CreateDirectory(fixture.Combine("own")).FullName;
        var map = Path.Combine(own, "torso_D.png");
        File.WriteAllBytes(map, SkinBuilderTrayTests.Png());
        tab.Send(new SkinTrayGathered(SkinTrayTools.Cleanup, "Demo look", own, false, [new SkinTrayItem { Path = map, Kind = "torso-diffuse" }]), character: "Female 1");
        Assert.Equal("Female 1", tab.Grid.SelectedCharacter!.Name);
        Assert.Equal(["Female 1", "Female 3"], tab.Grid.Characters.Select(c => c.Label));
        tab.Grid.SelectedCharacter = tab.Grid.Characters[1];
        Assert.False(tab.Grid.HasUvProblem);

        // Then a converted skin takes its place.
        Slot(tab, SkinRegion.Torso, SkinMap.Diffuse).ClearCommand.Execute(null);
        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));
        Assert.True(tab.Grid.HasUvProblem);
        Assert.Contains("made for the Base Female UV set, but Female 3 uses Olympia", tab.Grid.UvText);
        Assert.Equal(["Bess", "Lexi"], tab.Grid.OfferedMatches);
        Assert.Equal(["Female 3 (doesn't fit)", "Bess", "Lexi"], tab.Grid.Characters.Select(c => c.Label));
        Assert.Equal("Female 3", tab.Grid.SelectedCharacter!.Name); // never changed behind the user's back

        tab.Grid.UseCharacterCommand.Execute("Bess");
        Assert.False(tab.Grid.HasUvProblem);
        Assert.Empty(tab.Grid.OfferedMatches);
        Assert.Equal(["Bess", "Lexi"], tab.Grid.Characters.Select(c => c.Label));
        Assert.Equal("Bess", Written(tab).Character);

        // One map of the other look among them: the slot is named.
        var cleanup = tab.Groups.Single(g => g.Model.Tool == SkinTrayTools.Cleanup);
        Slot(tab, SkinRegion.Torso, SkinMap.Diffuse).Drop(cleanup.Items[0]);
        Assert.True(tab.Grid.HasUvProblem);
        Assert.Contains("these aren't: Torso Diffuse (Olympia)", tab.Grid.UvText);
        Assert.Empty(tab.Grid.OfferedMatches); // Bess fits the rest
    }

    [Fact]
    public async Task Before_the_plugin_has_reported_characters_a_converted_skin_still_gets_one_and_the_list_follows_the_report()
    {
        var all = _characters;
        _characters = [];
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));
        Assert.Equal("Lexi", tab.Grid.SelectedCharacter!.Name);
        Assert.Contains("load the Var Manager plugin", tab.Grid.UvText);

        _characters = all;
        await tab.Grid.ReloadCharactersAsync();
        Assert.Equal(2, tab.Grid.Characters.Count);
        Assert.Equal("Lexi uses the Base Female UV set, like the maps.", tab.Grid.UvText);
    }

    [Fact]
    public async Task A_tools_send_carries_its_looks_character_only_when_it_can_be_relied_on()
    {
        var fixture = Fixture(new JobRegistry().Register(new SkinBuilderTrayTests.FakeMaps(CleanupTabViewModel.CleanJobType, "faceD_clean")));
        var tab = fixture.Studio.SkinBuilder;
        var cleanup = TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        await cleanup.RunAsync().WaitAsync(TextureStudioRunTests.Limit);
        cleanup.History.First().SendCommand.Execute(null);
        Assert.Equal("Female 1", tab.Groups[0].Model.Character); // the look's preset names it
        tab.Groups[0].RemoveCommand.Execute(null);
        cleanup.SendToSkinBuilderCommand.Execute(null);
        Assert.Equal("Female 1", tab.Groups[0].Model.Character);
        Assert.Equal("Female 1", tab.Grid.SelectedCharacter!.Name);
    }

    [Fact]
    public void A_slot_takes_a_file_or_a_dropped_map_and_can_be_emptied()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var decal = Slot(tab, SkinRegion.Limbs, SkinMap.Decal);
        Assert.Equal("Limbs Decal: empty", decal.AutomationText);
        Assert.False(decal.ClearCommand.CanExecute(null));
        decal.PickFileCommand.Execute(null); // dialog cancelled
        Assert.True(decal.IsEmpty);

        _pick = fixture.Combine("tattoo_1.png");
        File.WriteAllBytes(_pick, SkinBuilderTrayTests.Png());
        decal.PickFileCommand.Execute(null);
        Assert.Equal("Limbs Decal: tattoo_1.png", decal.AutomationText);
        Assert.Contains("Nothing says which UV set", tab.Grid.UvText);
        Assert.Equal(4, tab.Grid.Characters.Count); // every known character

        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));
        var items = tab.Groups[0].Items;
        decal.Drop(items.Single(i => i.Kind == "eye"));
        Assert.Equal("tattoo_1.png", decal.FileName); // no eye slots in a skin preset
        Assert.True(tab.Grid.NoticeIsWarning);
        decal.Drop(items.Single(i => i.Kind == "torso-diffuse"));
        Assert.Equal("skin_torso_D_000003.png", decal.FileName);
        Assert.Contains("the tray says this map is Torso D", tab.Grid.Notice, StringComparison.OrdinalIgnoreCase);

        decal.ClearCommand.Execute(null);
        Assert.True(decal.IsEmpty);
        Assert.Null(decal.Thumbnail);
        Assert.True(File.Exists(_pick));
    }

    [Fact]
    public void A_missing_map_shows_as_missing_in_its_slot()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var folder = SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set"));
        tab.AddFolder(folder);
        File.Delete(Path.Combine(folder, "skin_torso_D_000003.png"));
        tab.Refresh();

        var torso = Slot(tab, SkinRegion.Torso, SkinMap.Diffuse);
        Assert.True(torso.IsMissing);
        Assert.Null(torso.Thumbnail);
        Assert.Equal("4 of 24 slots filled, 1 missing", tab.Grid.SummaryText);
        Assert.DoesNotContain(torso.Choices(), c => c.Label.Contains("skin_torso")); // a missing file isn't offered

        tab.Grid.ClearAllCommand.Execute(null);
        tab.Groups[0].FillGridCommand.Execute(null);
        Assert.True(torso.IsEmpty);
        Assert.Contains("the file is missing: Torso Diffuse", tab.Grid.Notice);
    }

    [Fact]
    public void The_genital_blend_can_be_set_only_while_its_slots_are_empty()
    {
        var fixture = Fixture();
        var grid = fixture.Studio.SkinBuilder.Grid;
        Assert.True(grid.CanBlendTextures);
        Assert.False(grid.AutoBlendTextures); // VaM's defaults
        Assert.True(grid.AutoBlendSurface);
        grid.AutoBlendTextures = true;
        grid.HueOffset = "7";
        Assert.Equal("1", grid.HueOffset); // VaM's limit
        grid.HueOffset = "0,04"; // a comma is a decimal point too
        Assert.Equal("0.04", grid.HueOffset);
        grid.HueOffset = "lots";
        Assert.Equal("0.04", grid.HueOffset);
        grid.AutoBlendSurface = false;
        Assert.Equal(0.04f, Written(fixture.Studio.SkinBuilder).AutoBlendGenitalHueOffset);

        _pick = fixture.Combine("genitals_D.png");
        File.WriteAllBytes(_pick, SkinBuilderTrayTests.Png());
        var slot = Slot(fixture.Studio.SkinBuilder, SkinRegion.Genitals, SkinMap.Diffuse);
        slot.PickFileCommand.Execute(null);
        Assert.False(grid.CanBlendTextures);
        Assert.False(grid.AutoBlendTextures);
        grid.AutoBlendTextures = true; // ignored
        Assert.False(Written(fixture.Studio.SkinBuilder).AutoBlendGenitalTextures);
        slot.ClearCommand.Execute(null);
        Assert.True(grid.AutoBlendTextures);
        Assert.False(grid.AutoBlendSurface);
    }

    [Fact]
    public void The_grid_survives_a_restart_and_a_corrupt_file_says_so()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));
        tab.Grid.UseCharacterCommand.Execute("Bess");

        var again = Restart(fixture);
        Assert.Equal(tab.Grid.Slots.Select(s => s.Entry?.Path), again.Grid.Slots.Select(s => s.Entry?.Path));
        Assert.Equal("Bess", again.Grid.SelectedCharacter!.Name);
        Assert.Null(again.Grid.Notice);

        // A slot the user changed: after a restart a new converted set still doesn't take the grid.
        _pick = fixture.Combine("mine_D.png");
        File.WriteAllBytes(_pick, SkinBuilderTrayTests.Png());
        Slot(tab, SkinRegion.Face, SkinMap.Diffuse).PickFileCommand.Execute(null);
        again = Restart(fixture);
        again.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "later")));
        Assert.Equal(_pick, Slot(again, SkinRegion.Face, SkinMap.Diffuse).Entry!.Path);
        Assert.Contains("press Fill grid", again.Notice);

        File.WriteAllText(fixture.Paths.SkinGridFile, "{ \"schemaVersion\": 2, \"character\": \"Bess\" }");
        again = Restart(fixture);
        Assert.Contains("newer version", again.Grid.Notice);

        File.WriteAllText(fixture.Paths.SkinGridFile, "{ not json");
        File.WriteAllText(fixture.Paths.SkinGridFile + ".bak", "{ not json");
        again = Restart(fixture);
        Assert.Equal("0 of 24 slots filled", again.Grid.SummaryText);
        Assert.True(again.Grid.NoticeIsWarning);
        Assert.Contains("starts empty", again.Grid.Notice);
    }

    /// <summary>The window's own drop handling (files into the inbox) must leave a tray map to the slots, or a drop never reaches them.</summary>
    [Fact]
    public void The_window_leaves_a_dragged_tray_map_to_the_slots()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var setEffect = typeof(MainWindow).GetMethod("SetDropEffect", BindingFlags.NonPublic | BindingFlags.Static)!;
                bool TakenByWindow(DataObject data)
                {
                    var args = (DragEventArgs)Activator.CreateInstance(typeof(DragEventArgs), BindingFlags.NonPublic | BindingFlags.Instance, null,
                        [data, DragDropKeyStates.None, DragDropEffects.Copy, new UIElement(), new Point()], null)!;
                    args.RoutedEvent = DragDrop.PreviewDragOverEvent;
                    setEffect.Invoke(null, [args]);
                    return args.Handled;
                }
                Assert.False(TakenByWindow(new DataObject(SkinTrayDrag.Format, new object())));
                Assert.True(TakenByWindow(new DataObject(DataFormats.FileDrop, new[] { @"C:\x.var" })));
            }
            catch (Exception e)
            {
                failure = e;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(1)));
        Assert.Null(failure);
    }
}
