using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T13-4 acceptance on the Skin Builder tab: each slider on the screen writes its own preset field, and a profile
/// attached to a set loads with it. Also typed numbers, values outside the span, colors, the profile buttons,
/// kept changes with Undo, missing and corrupt files, and a restart.
/// </summary>
public class SkinSlidersViewModelTests : IDisposable
{
    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private static readonly IReadOnlyList<CharacterUvSet> Characters =
        [.. new[] { "Female 1", "Kayla", "Lexi", "Unlisted" }.Select(n => new CharacterUvSet { Character = n, UvSet = "UV: Base Female", Gender = "female" })];

    private StudioFixture Fixture()
    {
        var fixture = new StudioFixture(characters: () => Characters);
        _fixtures.Add(fixture);
        fixture.Studio.SelectedPage = fixture.Studio.SkinBuilder;
        return fixture;
    }

    /// <summary>The tab after the app was closed and started again over the same data folder.</summary>
    private static SkinBuilderViewModel Restart(StudioFixture fixture)
    {
        fixture.Studio.SkinBuilder.Grid.Sliders.Flush();
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: StudioWork.Inline, characters: () => Characters);
        studio.SelectedPage = studio.SkinBuilder;
        return studio.SkinBuilder;
    }

    private static (bool Added, string Message) Send(SkinBuilderViewModel tab, string hash, string source = "demo", string folder = @"C:\nowhere") =>
        tab.Send(new SkinTrayGathered(SkinTrayTools.Convert, source, folder, false,
            [new SkinTrayItem { Path = Torso(hash, source, folder), Kind = "torso-diffuse" }]));

    private static string Torso(string hash, string source, string folder) => Path.Combine(folder, $"{source}_torso_D_{hash}.png");

    /// <summary>A folder with the map a send names: only a file that is there fills a slot.</summary>
    private static string Folder(StudioFixture fixture, string name, string hash, string source = "demo")
    {
        var folder = Directory.CreateDirectory(fixture.Combine(name)).FullName;
        File.WriteAllBytes(Torso(hash, source, folder), StudioFixture.Grey(16, 0.5f));
        return folder;
    }

    private static SkinPreset Written(SkinBuilderViewModel tab)
    {
        var preset = SkinPreset.Create("");
        tab.Grid.Model.WriteTo(preset, e => e.Path);
        return preset;
    }

    private static SkinNumberViewModel Number(SkinSlidersViewModel sliders, string field) => sliders.Numbers.Single(n => n.Field == field);

    private static void Pick(SkinSlidersViewModel sliders, string name) => sliders.SelectedProfile = sliders.Profiles.Single(p => p.Name == name);

    private static void SaveAs(SkinSlidersViewModel sliders, string name)
    {
        sliders.SaveAsCommand.Execute(null);
        sliders.NameText = name;
        sliders.SaveNameCommand.Execute(null);
    }

    [Fact]
    public void Every_slider_color_and_choice_on_the_screen_writes_the_field_it_is_named_after()
    {
        var tab = Fixture().Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        tab.Grid.UseCharacterCommand.Execute("Lexi");
        Assert.Equal(9, sliders.Numbers.Count);
        Assert.Equal(3, sliders.Colors.Count);
        Assert.Equal(2, sliders.Choices.Count);

        for (var i = 0; i < sliders.Numbers.Count; i++)
        {
            var slider = sliders.Numbers[i];
            slider.Position = 0.101 + i / 100.0;
            Assert.Equal(SkinPreset.FormatFloat((float)Math.Round(0.101 + i / 100.0, 3)), Written(tab).GetField("skin", slider.Field));
        }
        for (var i = 0; i < sliders.Colors.Count; i++)
        {
            var color = sliders.Colors[i];
            color.Hue = 0.1 * (i + 1);
            color.Saturation = 0.25;
            color.Value = 0.75;
            Assert.Equal(new HsvColor((float)Math.Round(0.1 * (i + 1), 4), 0.25f, 0.75f), Written(tab).GetSkinColor(color.Field));
        }
        foreach (var (choice, value) in sliders.Choices.Zip(["B", "Pink"]))
        {
            choice.Selected = choice.Items.Single(c => c.Value == value);
            Assert.Equal(value, Written(tab).GetField("skin", choice.Kind));
        }
        // Nothing was overwritten by a later one.
        Assert.Equal("0.101", Written(tab).GetField("skin", sliders.Numbers[0].Field));
    }

    [Fact]
    public void A_profile_attached_to_a_set_loads_when_the_set_is_sent_again_after_a_restart()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        var sliders = tab.Grid.Sliders;
        Assert.False(sliders.HasAttached);
        Number(sliders, SkinPreset.Gloss).Text = "7,5"; // a comma is a decimal point too
        Assert.True(sliders.IsChanged);
        Assert.False(sliders.CanAttach); // unsaved settings can't be attached
        Assert.Contains("save them in a profile first", sliders.SetText);

        SaveAs(sliders, "Glossy");
        Assert.Equal("Glossy", sliders.SelectedProfile!.Name);
        Assert.True(sliders.CanAttach);
        sliders.AttachCommand.Execute(null);
        Assert.Contains("Glossy is attached to this set (Convert · demo)", sliders.SetText);

        // Another set, with other sliders; then the first one again from another folder.
        Pick(sliders, "Lexi (VaM default)");
        tab = Restart(fixture);
        sliders = tab.Grid.Sliders;
        Assert.Equal("6", Number(sliders, SkinPreset.Gloss).Text);
        Send(tab, "0000b1", "other", Folder(fixture, "two", "0000b1", "other"));
        Assert.Equal("6", Number(sliders, SkinPreset.Gloss).Text);
        var message = Send(tab, "0000a1", folder: Folder(fixture, "three", "0000a1")).Message;

        Assert.Equal("7.5", Number(sliders, SkinPreset.Gloss).Text);
        Assert.Equal("Glossy", sliders.SelectedProfile!.Name);
        Assert.Contains("Loaded the profile Glossy", sliders.Notice);
        Assert.Contains("set from its profile Glossy", message);
        Assert.Equal("7.5", Written(tab).GetField("skin", "Gloss"));
        // Saved with the rest of the work.
        Assert.Equal("7.5", Number(Restart(fixture).Grid.Sliders, SkinPreset.Gloss).Text);

        sliders.DetachCommand.Execute(null);
        Assert.False(sliders.HasAttached);
        Assert.Contains("No profile is attached", sliders.SetText);
        Assert.Equal("7.5", Number(sliders, SkinPreset.Gloss).Text);
    }

    [Fact]
    public void Sliders_changed_by_hand_are_kept_and_the_sets_profile_is_one_press_away()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        Pick(sliders, "Kayla");
        sliders.AttachCommand.Execute(null);
        Pick(sliders, "Lexi (VaM default)");
        Number(sliders, SkinPreset.Gloss).Position = 3;

        tab.Groups[0].FillGridCommand.Execute(null);
        Assert.Equal("3", Number(sliders, SkinPreset.Gloss).Text);
        Assert.True(sliders.NoticeIsWarning);
        Assert.Contains("Your own changes to the sliders were kept", sliders.Notice);
        Assert.True(sliders.CanLoadAttached);

        sliders.LoadAttachedCommand.Execute(null);
        Assert.Equal("Kayla", sliders.SelectedProfile!.Name);
        Assert.Equal("6.132", Number(sliders, SkinPreset.Gloss).Text);
        Assert.False(sliders.CanLoadAttached);
        Assert.True(sliders.CanUndo);
        sliders.UndoCommand.Execute(null);
        Assert.Equal("3", Number(sliders, SkinPreset.Gloss).Text);
        Assert.Equal("Lexi (VaM default)", sliders.SelectedProfile!.Name);
        Assert.False(sliders.CanUndo);

        // Reset all can be undone as well.
        sliders.ResetAllCommand.Execute(null);
        Assert.False(sliders.IsChanged);
        sliders.UndoCommand.Execute(null);
        Assert.Equal("3", Number(sliders, SkinPreset.Gloss).Text);

        // Emptying the slots leaves the sliders alone.
        tab.Grid.ClearAllCommand.Execute(null);
        Assert.Equal("3", Number(sliders, SkinPreset.Gloss).Text);
        Assert.Contains("Fill the slots first", sliders.SetText);
    }

    [Fact]
    public void A_value_outside_the_span_shows_on_a_longer_slider_and_is_never_clamped()
    {
        var sliders = Fixture().Studio.SkinBuilder.Grid.Sliders;
        var bump = Number(sliders, SkinPreset.SpecularBumpiness);
        Assert.Equal((0, 1), (bump.Minimum, bump.Maximum));
        Pick(sliders, "Kayla");
        Assert.Equal("1.464", bump.Text);
        Assert.Equal(1.464, bump.Maximum, 3);
        Assert.True(bump.IsOutside);
        Assert.False(sliders.IsChanged);

        bump.Text = "-2";
        Assert.Equal((-2, 1), (bump.Minimum, bump.Maximum));
        Assert.Equal(-2, bump.Position);
        bump.Text = "0.5";
        Assert.Equal((0, 1), (bump.Minimum, bump.Maximum));
        Assert.False(bump.IsOutside);
        foreach (var bad in new[] { "", "abc", "NaN", "1e99" })
        {
            bump.Text = bad;
            Assert.Equal("0.5", bump.Text);
        }
        bump.ResetCommand.Execute(null);
        Assert.Equal("1.464", bump.Text);
        Assert.False(bump.ResetCommand.CanExecute(null));
        Assert.Contains("1.464, from Kayla", bump.ResetToolTip);
    }

    [Fact]
    public void One_part_of_a_color_changes_without_touching_the_others()
    {
        var tab = Fixture().Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        var color = sliders.Colors.Single(c => c.Field == SkinPreset.SpecularColor);
        var model = tab.Grid.Model.Sliders;
        var lexi = model.Color(SkinPreset.SpecularColor);

        // The picker shows the values back to itself: no change.
        color.Hue = lexi.H;
        color.Saturation = lexi.S;
        color.Hex = "e1edff";
        Assert.Equal(lexi, model.Color(SkinPreset.SpecularColor));

        color.Value = 0.5;
        Assert.Equal(lexi with { V = 0.5f }, model.Color(SkinPreset.SpecularColor));
        color.Hex = "nonsense";
        Assert.Equal(lexi with { V = 0.5f }, model.Color(SkinPreset.SpecularColor));
        color.Hex = "#FF0000";
        Assert.Equal(new HsvColor(0, 1, 1), model.Color(SkinPreset.SpecularColor));
        color.ResetCommand.Execute(null);
        Assert.Equal(lexi, model.Color(SkinPreset.SpecularColor));

        // One picker at a time.
        sliders.Colors[0].IsOpen = true;
        color.IsOpen = true;
        Assert.False(sliders.Colors[0].IsOpen);
        Assert.Same(color, sliders.OpenColor);
        color.IsOpen = false;
        Assert.False(sliders.HasOpenColor);
    }

    [Fact]
    public void Face_and_Nails_follow_the_character()
    {
        var tab = Fixture().Studio.SkinBuilder;
        var (face, nails) = (tab.Grid.Sliders.Choices[0], tab.Grid.Sliders.Choices[1]);
        Assert.False(face.CanChoose); // no character yet
        Assert.Equal("Pick a character first.", face.Hint);

        tab.Grid.UseCharacterCommand.Execute("Kayla");
        Assert.Equal(["Nude (default)", "Burgandy", "Red", "Orange", "Green"], face.Items.Select(i => i.Label));
        Assert.Equal("", face.Selected!.Value);
        nails.Selected = nails.Items.Single(i => i.Value == "Red");
        face.Selected = face.Items.Single(i => i.Value == "Green");
        Assert.Equal("Green", Written(tab).Face);

        tab.Grid.UseCharacterCommand.Execute("Lexi");
        Assert.Equal("Nude (default)", face.Selected!.Label);
        Assert.Equal("Lexi has no Green, so its default is used.", face.Hint);
        Assert.Equal("Red", nails.Selected!.Value); // Lexi has it too
        Assert.Null(Written(tab).Face);

        tab.Grid.UseCharacterCommand.Execute("Female 1");
        Assert.False(nails.CanChoose);
        Assert.Contains("no Nails choices", nails.Hint);

        tab.Grid.UseCharacterCommand.Execute("Unlisted");
        Assert.Equal(["Default", "Green"], face.Items.Select(i => i.Label));
        Assert.Equal("Green", face.Selected!.Value);

        // Back to the first: the choices are still there.
        tab.Grid.UseCharacterCommand.Execute("Kayla");
        Assert.Equal("Green", face.Selected!.Value);
    }

    [Fact]
    public void Own_profiles_are_saved_renamed_overwritten_and_deleted_and_built_in_ones_cant_be_changed()
    {
        var fixture = Fixture();
        var sliders = fixture.Studio.SkinBuilder.Grid.Sliders;
        Assert.False(sliders.OverwriteCommand.CanExecute(null));
        Assert.False(sliders.RenameCommand.CanExecute(null));
        Assert.False(sliders.DeleteCommand.CanExecute(null));

        Number(sliders, SkinPreset.Gloss).Position = 4;
        Assert.False(sliders.OverwriteCommand.CanExecute(null));
        sliders.SaveAsCommand.Execute(null);
        sliders.NameText = "kayla";
        Assert.Contains("already a profile named", sliders.NameProblem);
        sliders.SaveNameCommand.Execute(null);
        Assert.True(sliders.IsNaming); // still open, to type another
        sliders.NameText = "Soft";
        sliders.SaveNameCommand.Execute(null);
        Assert.False(sliders.IsNaming);
        Assert.Equal(["Lexi (VaM default)", "Kayla", "Soft"], sliders.Profiles.Select(p => p.Name));
        Assert.False(sliders.IsChanged);

        Number(sliders, SkinPreset.Gloss).Position = 5;
        sliders.OverwriteCommand.Execute(null);
        Assert.False(sliders.IsChanged);
        sliders.RenameCommand.Execute(null);
        Assert.Equal("Soft", sliders.NameText);
        sliders.NameText = "Softer";
        sliders.SaveNameCommand.Execute(null);
        Assert.Equal("Softer", sliders.SelectedProfile!.Name);

        var again = Restart(fixture).Grid.Sliders;
        Assert.Equal("Softer", again.SelectedProfile!.Name);
        Assert.Equal("5", Number(again, SkinPreset.Gloss).Text);

        // Deleting asks first, and leaves the sliders.
        string? asked = null;
        fixture.Studio.Confirm = text => { asked = text; return false; };
        sliders.DeleteCommand.Execute(null);
        Assert.Contains("Delete the profile Softer?", asked);
        Assert.Equal(3, sliders.Profiles.Count);
        fixture.Studio.Confirm = _ => true;
        sliders.DeleteCommand.Execute(null);
        Assert.Equal(2, sliders.Profiles.Count);
        Assert.Null(sliders.SelectedProfile);
        Assert.True(sliders.IsChanged);
        Assert.Equal("5", Number(sliders, SkinPreset.Gloss).Text);
        Assert.Contains("aren't saved in a profile", sliders.ProfileText);
    }

    [Fact]
    public void A_drag_is_saved_once_when_it_ends()
    {
        var fixture = Fixture();
        var sliders = fixture.Studio.SkinBuilder.Grid.Sliders;
        sliders.BeginDrag();
        foreach (var position in new[] { 3.0, 4.0, 5.12345 })
            Number(sliders, SkinPreset.Gloss).Position = position;
        Assert.False(File.Exists(fixture.Paths.SkinGridFile));
        sliders.EndDrag();
        Assert.Equal("5.123", Number(Restart(fixture).Grid.Sliders, SkinPreset.Gloss).Text);
    }

    [Fact]
    public void A_rename_stays_with_the_profile_it_was_started_on()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        SaveAs(sliders, "First");
        sliders.AttachCommand.Execute(null);
        SaveAs(sliders, "Second");

        // The set's profile loads by itself while the name is being typed.
        sliders.RenameCommand.Execute(null);
        tab.Groups[0].FillGridCommand.Execute(null);
        Assert.Equal("First", sliders.SelectedProfile!.Name);
        sliders.NameText = "Renamed";
        sliders.SaveNameCommand.Execute(null);
        Assert.Equal(["First", "Renamed"], sliders.Profiles.Skip(2).Select(p => p.Name));
        Assert.Contains("Renamed", sliders.Notice);

        // Picking a built-in one in between.
        sliders.RenameCommand.Execute(null);
        Assert.Equal("New name for First", sliders.NameLabel);
        Pick(sliders, "Kayla");
        sliders.NameText = "Again";
        sliders.SaveNameCommand.Execute(null);
        Assert.Equal(["Again", "Renamed"], sliders.Profiles.Skip(2).Select(p => p.Name));
        Assert.Contains("Again", sliders.Notice);
        Assert.Equal("Kayla", sliders.SelectedProfile!.Name);

        // Deleting the profile closes its name field, and says what happened.
        Pick(sliders, "Again");
        sliders.RenameCommand.Execute(null);
        sliders.DeleteCommand.Execute(null);
        Assert.False(sliders.IsNaming);
        Assert.Contains("Deleted", sliders.Notice);
    }

    [Fact]
    public void Undo_survives_a_profile_that_loads_by_itself_and_a_rename()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        Pick(sliders, "Kayla");
        sliders.AttachCommand.Execute(null);
        SaveAs(sliders, "Mine");
        Number(sliders, SkinPreset.Gloss).Position = 3;
        sliders.ResetAllCommand.Execute(null);
        sliders.RenameCommand.Execute(null);
        sliders.NameText = "Yours";
        sliders.SaveNameCommand.Execute(null);
        Assert.True(sliders.CanUndo);

        tab.Groups[0].FillGridCommand.Execute(null);
        Assert.Equal("Kayla", sliders.SelectedProfile!.Name);
        Assert.True(sliders.CanUndo);
        Assert.Contains("Undo", sliders.Notice);
        sliders.UndoCommand.Execute(null);
        Assert.Equal("3", Number(sliders, SkinPreset.Gloss).Text);
        Assert.Equal("Yours", sliders.SelectedProfile!.Name);

        // A new change is what ends it.
        sliders.ResetAllCommand.Execute(null);
        Number(sliders, SkinPreset.Gloss).Position = 4;
        Assert.False(sliders.CanUndo);
    }

    [Fact]
    public void The_notice_only_names_the_button_when_it_is_there()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        // A set with a face only, Kayla attached to it.
        var face = fixture.Combine("face.png");
        File.WriteAllBytes(face, StudioFixture.Grey(16, 0.5f));
        var makeup = Path.Combine(Path.GetDirectoryName(face)!, "party_face_D_0000c1.png");
        File.Move(face, makeup);
        tab.Send(new SkinTrayGathered(SkinTrayTools.Cleanup, "party", "", false, [new SkinTrayItem { Path = makeup, Kind = "face-diffuse" }]));
        Pick(sliders, "Kayla");
        sliders.AttachCommand.Execute(null);

        // The slots now hold another skin's torso; only the face comes from that set.
        tab.Grid.ClearAllCommand.Execute(null);
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        tab.Groups.First(g => g.Header.Contains("demo")).FillGridCommand.Execute(null);
        Number(sliders, SkinPreset.Gloss).Position = 3;
        sliders.AttachCommand.Execute(null);
        var before = sliders.Notice;
        tab.Groups.First(g => g.Header.Contains("party")).FillGridCommand.Execute(null);
        Assert.Equal(2, tab.Grid.Model.Filled.Count);
        Assert.False(sliders.CanLoadAttached);
        Assert.Equal(before, sliders.Notice);
        Assert.Contains("(Convert · demo)", sliders.SetText);

        // The face is what the set is known by once the torso is out: notice and button agree again.
        tab.Grid.Slots.Single(s => s is { Region: SkinRegion.Torso, Map: SkinMap.Diffuse }).ClearCommand.Execute(null);
        tab.Groups.First(g => g.Header.Contains("party")).FillGridCommand.Execute(null);
        Assert.Contains("press Load the set's profile", sliders.Notice);
        Assert.True(sliders.CanLoadAttached);
    }

    [Fact]
    public void A_map_added_to_a_skin_leaves_the_sliders_that_skin_has()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        Pick(sliders, "Kayla");
        sliders.AttachCommand.Execute(null);
        Pick(sliders, "Lexi (VaM default)");
        var makeup = fixture.Combine("party_face_D_0000c1.png");
        File.WriteAllBytes(makeup, StudioFixture.Grey(16, 0.5f));
        tab.Send(new SkinTrayGathered(SkinTrayTools.Cleanup, "party", "", false, [new SkinTrayItem { Path = makeup, Kind = "face-diffuse" }]));
        tab.Groups.First(g => g.Header.Contains("party")).FillGridCommand.Execute(null);
        Assert.Equal(2, tab.Grid.Model.Filled.Count);
        Assert.Equal("Lexi (VaM default)", sliders.SelectedProfile!.Name);
    }

    [Fact]
    public void Saving_over_a_profile_names_the_other_sets_that_get_it()
    {
        var fixture = Fixture();
        var tab = fixture.Studio.SkinBuilder;
        var sliders = tab.Grid.Sliders;
        Send(tab, "0000a1", folder: Folder(fixture, "one", "0000a1"));
        SaveAs(sliders, "Mine");
        sliders.AttachCommand.Execute(null);
        Number(sliders, SkinPreset.Gloss).Position = 3;
        sliders.OverwriteCommand.Execute(null);
        Assert.DoesNotContain("attached", sliders.Notice); // only the set in the slots

        Send(tab, "0000b1", "other", Folder(fixture, "two", "0000b1", "other"));
        Number(sliders, SkinPreset.Gloss).Position = 4;
        sliders.OverwriteCommand.Execute(null);
        Assert.Contains("attached to another set (Convert · demo)", sliders.Notice);

        sliders.AttachCommand.Execute(null);
        Send(tab, "0000c1", "third", Folder(fixture, "three", "0000c1", "third"));
        Number(sliders, SkinPreset.Gloss).Position = 5;
        sliders.OverwriteCommand.Execute(null);
        Assert.Contains("attached to 2 other sets", sliders.Notice);
    }

    /// <summary>A timer the test runs by hand.</summary>
    private sealed class ManualTimer
    {
        private Action? _elapsed;

        public int Started { get; private set; }

        public IDisposable Start(TimeSpan after, Action elapsed)
        {
            Started++;
            _elapsed = elapsed;
            return new Handle(() => { if (_elapsed == elapsed) _elapsed = null; });
        }

        public bool Elapse()
        {
            var elapsed = _elapsed;
            _elapsed = null;
            elapsed?.Invoke();
            return elapsed is not null;
        }

        private sealed class Handle(Action stop) : IDisposable
        {
            public void Dispose() => stop();
        }
    }

    [Fact]
    public void Held_keys_are_saved_once_a_moment_after_the_last_change()
    {
        var fixture = Fixture();
        var timer = new ManualTimer();
        var sliders = fixture.Studio.SkinBuilder.Grid.Sliders;
        sliders.StartTimer = timer.Start;
        for (var i = 0; i < 20; i++)
            Number(sliders, SkinPreset.Gloss).Position += 0.1;
        sliders.Colors[0].Saturation = 0.5;
        Assert.False(File.Exists(fixture.Paths.SkinGridFile));
        Assert.True(timer.Elapse());
        Assert.Contains("\"Gloss\": 8", File.ReadAllText(fixture.Paths.SkinGridFile));
        Assert.False(timer.Elapse()); // nothing more to save

        // Not in the middle of a drag.
        Number(sliders, SkinPreset.Gloss).Position = 3;
        sliders.BeginDrag();
        timer.Elapse();
        Assert.Contains("\"Gloss\": 8", File.ReadAllText(fixture.Paths.SkinGridFile));
        sliders.EndDrag();
        Assert.Contains("\"Gloss\": 3", File.ReadAllText(fixture.Paths.SkinGridFile));
    }

    [Fact]
    public void A_waiting_change_is_saved_when_the_tab_or_the_screen_is_left_or_the_app_closes()
    {
        var fixture = Fixture();
        var studio = fixture.Studio;
        studio.IsSelected = true;
        var sliders = studio.SkinBuilder.Grid.Sliders;
        sliders.StartTimer = (_, _) => new System.IO.MemoryStream(); // never fires
        void Leaves(string gloss, Action leave)
        {
            Number(sliders, SkinPreset.Gloss).Text = gloss;
            Assert.False(File.Exists(fixture.Paths.SkinGridFile) && File.ReadAllText(fixture.Paths.SkinGridFile).Contains($"\"Gloss\": {gloss}"));
            leave();
            Assert.Contains($"\"Gloss\": {gloss}", File.ReadAllText(fixture.Paths.SkinGridFile));
        }
        Leaves("3.5", () => studio.SelectedPage = studio.Convert);
        studio.SelectedPage = studio.SkinBuilder;
        Leaves("4.5", () => studio.SelectedPage = studio.SelectedTab);
        studio.SelectedPage = studio.SkinBuilder;
        Leaves("5.5", () => studio.IsSelected = false);
        Leaves("6.5", () => studio.SkinBuilder.Grid.Sliders.Flush());
        // Also in the middle of a drag.
        sliders.BeginDrag();
        Leaves("7.5", () => studio.SkinBuilder.Grid.Sliders.Flush());
    }

    /// <summary>The view is taken out of the window mid-drag: WPF may clear its DataContext first.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_drag_ends_and_saves_when_the_view_goes_away(bool contextFirst)
    {
        var fixture = Fixture();
        var sliders = fixture.Studio.SkinBuilder.Grid.Sliders;
        sliders.StartTimer = (_, _) => new System.IO.MemoryStream();
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var view = new System.Windows.Controls.Grid { DataContext = sliders };
                _ = new SkinDragSaver(view);
                view.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
                Number(sliders, SkinPreset.Gloss).Position = 3;
                Assert.False(File.Exists(fixture.Paths.SkinGridFile));
                if (contextFirst)
                    view.DataContext = null;
                view.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.Contains("\"Gloss\": 3", File.ReadAllText(fixture.Paths.SkinGridFile));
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

    [Fact]
    public void Corrupt_files_say_so_and_the_sliders_still_work()
    {
        var fixture = Fixture();
        SaveAs(fixture.Studio.SkinBuilder.Grid.Sliders, "Mine");
        File.WriteAllText(fixture.Paths.SkinProfilesFile, "{ broken");
        File.Delete(fixture.Paths.SkinProfilesFile + ".bak");
        File.WriteAllText(Path.Combine(fixture.Data, SkinSliderRangeStore.FileName), "{ broken");

        var sliders = Restart(fixture).Grid.Sliders;
        Assert.Contains("couldn't be read", sliders.Notice);
        Assert.True(sliders.NoticeIsWarning);
        Assert.Equal(2, sliders.Profiles.Count);
        Assert.Equal((2, 8), (Number(sliders, SkinPreset.Gloss).Minimum, Number(sliders, SkinPreset.Gloss).Maximum));
        Assert.Null(sliders.SelectedProfile); // the profile is gone, its values aren't
        Assert.Equal("6", Number(sliders, SkinPreset.Gloss).Text);
    }
}
