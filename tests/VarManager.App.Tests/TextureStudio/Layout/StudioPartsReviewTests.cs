using System.Reflection;
using System.Windows;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;
using VarManager.Core.Thumbnails;
using VarManager.Fixtures;
using VarManager.Textures.Normals;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>U3-1: what the review of the parts asked for, without a page: the source cards over the real studio, the part strip, the picture's views, the bottom bar.</summary>
public class StudioPartsReviewTests : IDisposable
{
    private static readonly RelayCommand Nothing = new(() => { });

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Folder(string name, params string[] files)
    {
        var folder = Directory.CreateDirectory(_temp.Combine(name)).FullName;
        foreach (var file in files)
            File.WriteAllBytes(Path.Combine(folder, file), StudioFixture.Skin(StudioFixture.Size, 0.8f, 0.6f, 0.5f, 21));
        return folder;
    }

    // ------------------------------ 1, 10: the cards over the real studio ------------------------------

    [Fact]
    public async Task Back_to_the_library_look_works_with_the_studios_own_picker_and_loose_files()
    {
        string? next = null;
        using var fixture = new StudioFixture(pickFolder: _ => next);
        var studio = fixture.Studio;
        var card = StudioSourceCardViewModel.ForStudio("Keep the face of", "look", studio.Looks, studio.LookMaps);
        var look = studio.Looks.Items[0];
        studio.Looks.Selected = look;
        Assert.Equal((look.Label, "From your library"), (card.Name, card.Detail));
        Assert.False(card.CanGoBack);

        // The studio clears its pick when a folder takes over.
        next = Folder("Example folder", "FaceD.png", "TorsoD.png");
        card.IsPicking = true;
        card.Picker!.PickFolderCommand.Execute(null);
        await WaitFor(() => card.Folder is not null);
        Assert.Null(studio.Looks.Selected);
        Assert.Equal("Example folder", card.Name);
        Assert.EndsWith("Example folder, 2 pictures", card.Detail);
        Assert.False(card.IsPicking);
        Assert.True(card.CanGoBack);
        Assert.Contains("2 maps", card.Notice);

        // Also after the library was read again, which makes new entries.
        await studio.ReloadAsync();
        Assert.True(card.CanGoBack);
        card.BackToLibraryCommand.Execute(null);
        Assert.Equal(look.Key, studio.Looks.Selected?.Key);
        Assert.Equal((look.Label, "From your library"), (card.Name, card.Detail));
        Assert.Null(card.Folder);
        Assert.Null(card.Notice);
        Assert.False(studio.LookMaps.HasLoose);
        Assert.Equal(look.Key, studio.Look?.Key);
        Assert.False(card.CanGoBack);
    }

    [Fact]
    public async Task The_cards_of_two_tabs_over_the_same_look_always_say_the_same()
    {
        using var fixture = new StudioFixture();
        var studio = fixture.Studio;
        var swap = StudioSourceCardViewModel.ForStudio("Keep the face of", "look", studio.Looks, studio.LookMaps);
        var cleanup = StudioSourceCardViewModel.ForStudio("Working on", "look", studio.Looks, studio.LookMaps);
        studio.Looks.Selected = studio.Looks.Items[0];

        await studio.LookMaps.UseFolderAsync(Folder("Shared folder", "FaceD.png"));
        Assert.Equal(("Shared folder", "Shared folder"), (swap.Name, cleanup.Name));
        Assert.True(swap.CanGoBack && cleanup.CanGoBack);

        // A look picked on one tab takes the folder's place on both.
        cleanup.IsPicking = true;
        cleanup.Picker!.ChooseCommand.Execute(cleanup.Picker.Rows[^1]);
        Assert.Equal(studio.Looks.Selected!.Label, swap.Name);
        Assert.Equal(swap.Name, cleanup.Name);
        Assert.Null(swap.Folder);
        Assert.Null(cleanup.Folder);
        Assert.False(studio.LookMaps.HasLoose);

        // Cleared in the Map files section: back to the look.
        await studio.LookMaps.UseFolderAsync(Folder("Shared folder", "FaceD.png"));
        studio.LookMaps.ClearCommand.Execute(null);
        Assert.Equal(("No look chosen yet", "No look chosen yet"), (swap.Name, cleanup.Name));
    }

    [Fact]
    public async Task A_folder_that_cannot_be_used_says_why_and_changes_nothing()
    {
        using var fixture = new StudioFixture();
        var studio = fixture.Studio;
        var card = StudioSourceCardViewModel.ForStudio("Working on", "look", studio.Looks, studio.LookMaps);
        studio.Looks.Selected = studio.Looks.Items[0];
        card.IsPicking = true;
        await studio.LookMaps.UseFolderAsync(Folder("Empty folder"));
        Assert.True(card.IsPicking);
        Assert.Contains("nothing changed", card.Problem);
        Assert.Equal(card.Problem, card.Picker!.Problem);
        Assert.Equal(studio.Looks.Items[0].Label, card.Name);

        // The same while a folder is in use already.
        await studio.LookMaps.UseFolderAsync(Folder("Good folder", "FaceD.png"));
        Assert.Null(card.Problem);
        card.IsPicking = true;
        await studio.LookMaps.UseFolderAsync(_temp.Combine("Empty folder"));
        Assert.Contains("nothing changed", card.Problem);
        Assert.Equal("Good folder", card.Name);

        studio.Looks.Selected = studio.Looks.Items[0];
        Assert.Null(card.Problem);
    }

    [Fact]
    public void Own_files_on_top_of_a_look_are_counted()
    {
        using var fixture = new StudioFixture();
        var studio = fixture.Studio;
        var card = StudioSourceCardViewModel.ForStudio("Working on", "look", studio.Looks, studio.LookMaps);
        studio.Looks.Selected = studio.Looks.Items[0];
        var file = Path.Combine(Folder("One file", "FaceD.png"), "FaceD.png");
        studio.LookMaps.SetFile("face", "diffuse", file);
        Assert.Equal("From your library, with 1 file of your own", card.Detail);
        studio.LookMaps.ClearFile("face", "diffuse");
        Assert.Equal("From your library", card.Detail);

        // Files one by one and no look: the folder they are in is the source.
        studio.Looks.Selected = null;
        studio.LookMaps.SetFile("face", "diffuse", file);
        Assert.Equal("One file", card.Name);
    }

    [Fact]
    public void A_look_picked_elsewhere_takes_a_folders_place()
    {
        using var stage = new StudioStage(5);
        stage.PickBoth();
        stage.FaceCard.UseFolder(@"X:\Some folder");
        Assert.Null(stage.Looks.Selected);
        stage.Looks.Selected = stage.Looks.Items[2];
        Assert.Null(stage.FaceCard.Folder);
        Assert.Equal(stage.Looks.Items[2].Label, stage.FaceCard.Name);
        Assert.Equal(1, stage.Left);
    }

    // ------------------------------ 9: a card without a library ------------------------------

    [Fact]
    public void A_folder_card_has_its_own_buttons_a_count_and_a_problem()
    {
        using var stage = new StudioStage(0);
        var card = stage.ConvertCard;
        Assert.Equal(("No skin chosen yet", "Pick the folder with the skin's map files, or a package."), (card.Name, card.Detail));
        Assert.Equal(["Browse…", "Package…"], card.Actions.Select(a => a.Label));
        Assert.Null(card.Picker);
        Assert.False(card.ChangeCommand.CanExecute(null));
        card.IsPicking = true;
        Assert.Null(stage.ConvertSource.OpenPicker);

        card.UseFolder(@"X:\Skins\Example skin");
        card.FileCount = 24;
        Assert.Equal(("Example skin", @"From the folder Skins\Example skin, 24 pictures"), (card.Name, card.Detail));
        Assert.False(card.CanGoBack);
        card.Problem = "The folder is gone.";
        Assert.True(card.HasProblem);
        card.UseFolder(@"X:\Skins\Other skin");
        Assert.Null(card.Problem);
        Assert.Null(card.FileCount);
        card.IsLocked = true;
        Assert.False(card.CanChange);
    }

    // ------------------------------ 3: broken pictures ------------------------------

    [Fact]
    public async Task A_picture_cut_off_in_the_middle_gives_none()
    {
        var png = StudioFixture.Skin(256, 0.8f, 0.6f, 0.5f, 3);
        foreach (var length in new[] { 0, 8, 20, 40, 100, png.Length / 2 })
        {
            // A name of its own each time: WPF keeps what it read from a path.
            var cut = Path.Combine(_temp.Combine(), $"cut{length}.png");
            File.WriteAllBytes(cut, png[..length]);
            var image = await StudioThumbnails.LoadAsync(cut, 64, CancellationToken.None);
            var sheet = LoadSheet(cut);
            if (length > 40)
                continue;
            Assert.Null(image);
            Assert.Null(sheet);
        }
        foreach (var (name, start) in new[] { ("bad.bmp", "BM"), ("bad.tif", "II*\0"), ("bad.ico", "\0\0\u0001\0"), ("bad.jpg", "\u00FF\u00D8\u00FF\u00E0") })
        {
            var path = Path.Combine(_temp.Combine(), name);
            File.WriteAllBytes(path, [.. start.Select(c => (byte)c), .. new byte[64]]);
            Assert.Null(await StudioThumbnails.LoadAsync(path, 64, CancellationToken.None));
            Assert.Null(LoadSheet(path));
        }
    }

    [Fact]
    public async Task A_package_thumbnail_cut_off_in_the_middle_gives_none()
    {
        var png = StudioFixture.Skin(256, 0.8f, 0.6f, 0.5f, 3);
        var path = new VarBuilder("Studio", "Cut", 1).AddFile("Saves/scene/Cut.json", "{}").AddFile("Saves/scene/Cut.jpg", png[..40]).Build(_temp.Combine("AddonPackages"));
        var info = new FileInfo(path);
        var record = new IndexRecord { Path = path, Location = PackageLocation.AddonPackages, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
        Assert.Null(await new ThumbnailLoader(new ThumbnailCache(_temp.Combine("thumbs"))).LoadAsync(record, 64, CancellationToken.None));
    }

    private static object? LoadSheet(string path) =>
        typeof(StudioTabViewModel).GetMethod("LoadSheet", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [path]);

    // ------------------------------ 5: the part strip ------------------------------

    [Fact]
    public void A_change_of_look_tells_the_tab_once_and_remembers_the_users_part()
    {
        var told = new List<string>();
        var strip = new StudioPartStripViewModel(p => told.Add(p.Id));
        Assert.Null(strip.Selected);

        Look(TextureSlots.Face, TextureSlots.Torso, TextureSlots.Limbs, TextureSlots.Genitals);
        Assert.Equal([TextureSlots.Face], told);
        strip.Select(TextureSlots.Genitals);
        told.Clear();

        // The next look has no genitals, the one after it has no face, the last one has all of them.
        Look(TextureSlots.Torso, TextureSlots.Limbs);
        Assert.Equal([TextureSlots.Torso], told);
        Look(TextureSlots.Limbs);
        Assert.Equal([TextureSlots.Torso, TextureSlots.Limbs], told);
        Look(TextureSlots.Face, TextureSlots.Torso, TextureSlots.Limbs, TextureSlots.Genitals);
        Assert.Equal([TextureSlots.Torso, TextureSlots.Limbs, TextureSlots.Genitals], told);

        // New status texts for the same look say nothing.
        Look(TextureSlots.Face, TextureSlots.Torso, TextureSlots.Limbs, TextureSlots.Genitals);
        Assert.Equal(3, told.Count);
        Look();
        Assert.Null(strip.Selected);
        Look(TextureSlots.Genitals);
        Assert.Equal(TextureSlots.Genitals, strip.Selected?.Id);

        void Look(params string[] has)
        {
            strip.Update(() =>
            {
                foreach (var part in strip.Parts)
                    part.Block("no look yet");
                foreach (var part in strip.Parts.Where(p => has.Contains(p.Id)))
                    part.Show("ready");
            });
            Assert.Equal(has.Length == 0 ? 0 : 1, strip.Parts.Count(p => p is { IsSelected: true, IsAvailable: true }));
            Assert.DoesNotContain(strip.Parts, p => p is { IsSelected: true, IsAvailable: false });
        }
    }

    // ------------------------------ 6, 7, 8: the picture ------------------------------

    [Fact]
    public void A_part_picked_before_its_pictures_are_there_is_shown_when_they_come() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapPicture.ShowPart(TextureSlots.Limbs);
        stage.Preview.Update(StudioStage.Sources(false));
        Assert.Equal(TextureSlots.Limbs, stage.Preview.SelectedTile);

        // A job without that part never shows another one under its name.
        var all = StudioStage.Sources(false);
        stage.Preview.Update(all with { Tiles = [.. all.Tiles.Where(t => t.Zone != TextureSlots.Limbs)] });
        StudioStage.Pump(stage.Preview.Pending);
        Assert.False(stage.SwapPicture.ShowsContent);
        Assert.Equal("There is no picture of the limbs here.", stage.SwapPicture.MessageText);
        Assert.Empty(stage.SwapPicture.Maps);
        stage.Preview.Update(all);
        StudioStage.Pump(stage.Preview.Pending);
        Assert.Equal(TextureSlots.Limbs, stage.Preview.SelectedTile);
        Assert.True(stage.SwapPicture.ShowsContent);
    });

    [Fact]
    public void Picking_a_part_leaves_the_finished_maps() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapDone();
        stage.SwapPicture.ShowView(PreviewModes.Relit);
        stage.SwapPicture.ShowView(StudioPreviewPicture.ResultsView);
        Assert.True(stage.SwapPicture.ShowsResults);
        stage.SwapParts.Select(TextureSlots.Face);
        Assert.Equal(PreviewModes.Relit, stage.SwapPicture.View);
        Assert.Equal(TextureSlots.Face, stage.Preview.SelectedTile);
    });

    [Fact]
    public void A_problem_with_the_preview_shows_with_and_without_pictures() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.Preview.Update(PreviewSources.Empty);
        StudioStage.Pump(stage.Preview.Pending);
        // The preview's own "no job yet" is left out: the tab's empty text says it better.
        Assert.Equal("No look chosen yet", stage.SwapPicture.MessageTitle);
        stage.Preview.ShowProblem("The folder of this look can't be read.");
        Assert.Equal("The folder of this look can't be read.", stage.SwapPicture.MessageText);
        stage.SwapReady();
        StudioStage.Pump(stage.Preview.Pending);
        Assert.Null(stage.SwapPicture.Problem);
        stage.Preview.ShowProblem("The folder of this look can't be read.");
        Assert.Equal("The folder of this look can't be read.", stage.SwapPicture.MessageText);
    });

    [Fact]
    public void A_tab_adds_views_of_its_own() => StudioStage.OnSta(() =>
    {
        double zoom = 1;
        var preview = new StudioPreviewViewModel(false, (_, _) => new PreviewFrame(StudioStage.Skin(32, 0, true), null, null, TimeSpan.Zero));
        var results = new StudioResultsViewModel(_ => { });
        StudioPictureView spots = null!;
        spots = new StudioPictureView("spots", "Spots", "the tile")
        {
            IsFirst = true, Zoom = 1, ZoomStep = 2, Note = "5 spots",
            ZoomBy = f => spots.Zoom = zoom = Math.Clamp(zoom * f, 1, 32),
            Fit = () => spots.Zoom = zoom = 1,
            Actions = [new StudioAction("Undo", Nothing)],
            Toggles = [new StudioToggle("Outlines", () => true, _ => { })],
        };
        var set = new StudioPictureView("set", "All files", "the list") { IsAvailable = false, IsOfPart = false };
        var picture = new StudioPreviewPicture(preview, results, spots, set);
        Assert.Equal(["Spots", "Before / after", "Light it"], picture.Views.Select(v => v.Label));
        Assert.Equal(("spots", "the tile", "5 spots"), (picture.View, picture.Content, picture.NoteText));
        Assert.Equal(["Undo"], picture.Actions.Select(a => a.Label));
        Assert.Equal(["Outlines"], picture.Toggles.Select(t => t.Label));
        picture.ZoomInCommand.Execute(null);
        picture.ZoomInCommand.Execute(null);
        Assert.Equal("400%", picture.ZoomText);
        picture.FitCommand.Execute(null);
        Assert.Equal("100%", picture.ZoomText);
        // The wheel over the tab's own canvas.
        spots.Zoom = 8;
        Assert.Equal("800%", picture.ZoomText);
        spots.Problem = "The file is gone.";
        Assert.Equal("The file is gone.", picture.MessageText);
        spots.Problem = null;

        // A part is picked: the spots are of that part, the list of all files isn't.
        preview.Update(StudioStage.Sources(false));
        picture.ShowPart(TextureSlots.Torso);
        Assert.Equal("spots", picture.View);
        set.IsAvailable = true;
        Assert.Equal(["Spots", "Before / after", "Light it", "All files"], picture.Views.Select(v => v.Label));
        Assert.Equal("spots", picture.View);
        picture.ShowView("set");
        Assert.False(picture.ShowsZoom);
        Assert.Empty(picture.Actions);
        picture.ShowPart(TextureSlots.Face);
        Assert.Equal("spots", picture.View);
        picture.ShowView("set");
        set.IsAvailable = false;
        Assert.Equal("spots", picture.View);
    });

    [Fact]
    public void Light_it_has_the_skin_colour_switch_and_says_where_the_light_is() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        StudioStage.Pump(stage.Preview.Pending);
        Assert.Equal("Before. Press Swap the body to see the result.", stage.SwapPicture.NoteText);
        Assert.Empty(stage.SwapPicture.Toggles);
        stage.SwapPicture.ShowView(PreviewModes.Relit);
        StudioStage.Pump(stage.Preview.Pending);
        var colour = Assert.Single(stage.SwapPicture.Toggles);
        Assert.Equal("Skin colour", colour.Label);
        Assert.True(colour.IsOn);
        colour.IsOn = false;
        Assert.False(stage.Preview.UseAlbedo);
        Assert.Same(colour, Assert.Single(stage.SwapPicture.Toggles));
        Assert.StartsWith("Light from top left, 35° up.", stage.SwapPicture.NoteText);
        stage.Preview.SetLight(0, 50);
        Assert.StartsWith("Light from right, 50° up.", stage.SwapPicture.NoteText);

        stage.SwapDone();
        stage.SwapPicture.ShowView(PreviewModes.Compare);
        StudioStage.Pump(stage.Preview.Pending);
        Assert.Null(stage.SwapPicture.NoteText);
        stage.SwapPicture.Note = "Only the torso was swapped.";
        Assert.Equal("Only the torso was swapped.", stage.SwapPicture.NoteText);
    });

    [Fact]
    public void A_part_the_run_left_alone_says_so() => StudioStage.OnSta(() =>
    {
        var preview = new StudioPreviewViewModel(false, (_, _) => new PreviewFrame(StudioStage.Skin(32, 0, true), null, null, TimeSpan.Zero));
        var picture = new StudioPreviewPicture(preview);
        preview.Update(new PreviewSources([new PreviewTile("face", "Face", [new PreviewMapSource("diffuse", "a", null), new PreviewMapSource("normal", "a", "b")])], null, NormalDefaults.VaM));
        StudioStage.Pump(preview.Pending);
        Assert.Equal("The run left this map as it was.", picture.NoteText);
    });

    // ------------------------------ 13: the bottom bar, the results ------------------------------

    private static StudioActionBarViewModel Bar() => new(new StudioAction("Swap the body", Nothing, Id: "RunJob"), Nothing) { StoppedText = "The parts that were finished are kept." };

    [Fact]
    public void Late_progress_doesnt_undo_stopping()
    {
        var bar = Bar();
        bar.ShowRunning("Part 1", 0.2);
        bar.ShowCancelling();
        bar.ShowRunning("Part 2", 0.4);
        Assert.Equal((StudioRunState.Cancelling, "Stopping…"), (bar.State, bar.StatusText));
        Assert.Contains("are kept", bar.DetailText);
        bar.ShowCancelled();
        Assert.StartsWith("The parts that were finished are kept.", bar.DetailText);
        Assert.Contains("are kept", bar.CancelAction.ToolTip);
        bar.ShowRunning("Part 1", 0.1);
        Assert.Equal(StudioRunState.Running, bar.State);
    }

    [Fact]
    public void A_button_that_is_off_always_says_why()
    {
        var bar = Bar();
        bar.ShowBlocked([]);
        Assert.False(bar.CanPressPrimary);
        Assert.NotEqual("", bar.DetailText);
        Assert.Equal(bar.DetailText, bar.PrimaryToolTip);
        bar.ShowWaiting("Another job is running.");
        Assert.False(bar.CanPressPrimary);
        Assert.False(bar.IsBlocked);
        Assert.Equal("Another job is running.", bar.PrimaryToolTip);
        Assert.Equal("One moment…\nAnother job is running.", bar.FullText);
        bar.ShowReady();
        Assert.True(bar.CanPressPrimary);
    }

    [Fact]
    public void Results_can_do_without_a_heading_per_skin()
    {
        var results = new StudioResultsViewModel(_ => { });
        var files = Enumerable.Range(0, 40).Select(i => new StudioResultFile($@"X:\out\{i}.png", $"Skin {i}", SkinTrayKinds.Tile(TextureSlots.Torso, TextureSlots.Normal))).ToList();
        results.Show(files);
        Assert.Equal(40, results.Groups.Count);
        results.Show(files, bySkin: false);
        var group = Assert.Single(results.Groups);
        Assert.Equal(("Skin 0", "Torso, relief"), (group.Items[0].Title, group.Items[0].Detail));
    }

    [Theory]
    [InlineData(2, 80, 243, 2)]
    [InlineData(4, 50, 243, 4)]
    [InlineData(4, 90, 243, 2)]
    [InlineData(3, 90, 243, 2)]
    [InlineData(3, 130, 243, 1)]
    public void Choices_go_on_more_lines_before_a_word_is_broken(int count, double widest, double width, int columns) =>
        Assert.Equal(columns, StudioSegmentsPanel.Columns(count, widest, width));

    private static async Task WaitFor(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++)
            await Task.Delay(10);
        Assert.True(done());
    }
}
