using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;

namespace VarManager.App.Tests.TextureStudio.Layout;

/// <summary>U3-1: the view models of the new Texture Studio parts.</summary>
public class StudioPartsTests
{
    private static readonly RelayCommand Nothing = new(() => { });

    // ------------------------------ source bar and picker ------------------------------

    [Fact]
    public void A_card_says_what_to_do_until_something_is_picked()
    {
        using var stage = new StudioStage(5);
        Assert.Equal("No look chosen yet", stage.FaceCard.Name);
        Assert.Equal("Choose a look from your library, or a folder with its map files.", stage.FaceCard.Detail);
        Assert.Equal("Choose…", stage.FaceCard.ChangeText);
        Assert.Equal("No body chosen yet", stage.BodyCard.Name);

        stage.PickBoth();
        Assert.Equal("Example look", stage.FaceCard.Name);
        Assert.Equal("From your library", stage.FaceCard.Detail);
        Assert.Equal("Change…", stage.FaceCard.ChangeText);
        Assert.Equal("EL", stage.FaceCard.Initials);
        Assert.False(stage.FaceCard.CanGoBack);
    }

    [Fact]
    public void A_folder_replaces_the_look_and_back_to_the_library_look_undoes_it()
    {
        using var stage = new StudioStage(5);
        stage.PickBoth();
        stage.FaceCard.IsPicking = true;
        stage.FaceCard.UseFolder(@"X:\VaM\Custom\Textures\Example");
        Assert.False(stage.FaceCard.IsPicking);
        Assert.Equal("Example", stage.FaceCard.Name);
        Assert.Equal(@"From the folder Textures\Example", stage.FaceCard.Detail);
        Assert.Equal(@"X:\VaM\Custom\Textures\Example", stage.FaceCard.FullSource);
        Assert.True(stage.FaceCard.CanGoBack);

        stage.FaceCard.BackToLibraryCommand.Execute(null);
        Assert.Equal("Example look", stage.FaceCard.Name);
        Assert.False(stage.FaceCard.CanGoBack);
        Assert.Equal(1, stage.Left);
    }

    [Fact]
    public void Without_a_picked_look_there_is_no_way_back_from_a_folder()
    {
        using var stage = new StudioStage(5);
        stage.FaceCard.UseFolder(@"X:\Some folder");
        Assert.False(stage.FaceCard.CanGoBack);
    }

    [Fact]
    public void Picking_a_look_takes_the_place_of_a_folder()
    {
        using var stage = new StudioStage(5);
        stage.PickBoth();
        stage.FaceCard.UseFolder(@"X:\Some folder");
        stage.FaceCard.IsPicking = true;
        Assert.DoesNotContain(stage.FaceCard.Picker!.Rows, r => r.IsCurrent);
        var row = stage.FaceCard.Picker!.Rows.First(r => r.Item.Label == "Cobalt 2");
        stage.FaceCard.Picker!.ChooseCommand.Execute(row);
        Assert.Equal("Cobalt 2", stage.FaceCard.Name);
        Assert.Null(stage.FaceCard.Folder);
        Assert.False(stage.FaceCard.IsPicking);
        Assert.Equal(1, stage.Left);
    }

    [Fact]
    public void One_picker_is_open_at_a_time()
    {
        using var stage = new StudioStage(5);
        stage.FaceCard.ChangeCommand.Execute(null);
        Assert.Same(stage.FaceCard.Picker, stage.SwapSource.OpenPicker);
        stage.BodyCard.ChangeCommand.Execute(null);
        Assert.Same(stage.BodyCard.Picker, stage.SwapSource.OpenPicker);
        Assert.False(stage.FaceCard.IsPicking);
        stage.BodyCard.Picker!.CloseCommand.Execute(null);
        Assert.Null(stage.SwapSource.OpenPicker);
    }

    [Fact]
    public void While_a_job_runs_the_source_is_locked_and_an_open_picker_closes()
    {
        using var stage = new StudioStage(5);
        stage.PickBoth();
        stage.FaceCard.UseFolder(@"X:\Some folder");
        stage.FaceCard.IsPicking = true;
        stage.FaceCard.IsLocked = true;
        Assert.False(stage.FaceCard.IsPicking);
        Assert.False(stage.FaceCard.ChangeCommand.CanExecute(null));
        Assert.False(stage.FaceCard.CanGoBack);
        stage.FaceCard.IsPicking = true;
        Assert.False(stage.FaceCard.IsPicking);
    }

    [Fact]
    public void The_list_shows_favorites_first_and_only_what_is_missing()
    {
        using var stage = new StudioStage(12);
        stage.PickBoth();
        stage.FaceCard.IsPicking = true;
        var rows = stage.FaceCard.Picker!.Rows;
        Assert.Equal(["Cobalt 2", "Example look"], rows.Take(2).Select(r => r.Item.Label).Order());
        Assert.All(rows.Take(2), r => Assert.True(r.Item.IsFavorite));
        Assert.All(rows.Skip(2), r => Assert.False(r.Item.IsFavorite));
        Assert.Equal("", rows.First(r => r.Item.Label == "Example look").Missing);
        Assert.Equal("no genitals", rows.First(r => r.Item.Label == "Example body").Missing);
        Assert.Equal("no limbs, no genitals", rows.First(r => r.Item.Label == "Ember 4").Missing);
        Assert.Contains("no limbs, no genitals", rows.First(r => r.Item.Label == "Ember 4").SpokenName);
        Assert.Single(rows, r => r.IsCurrent);
    }

    [Fact]
    public void Searching_counts_and_never_drops_the_pick()
    {
        using var stage = new StudioStage(312);
        stage.PickBoth();
        stage.BodyCard.IsPicking = true;
        var picker = stage.BodyCard.Picker!;
        Assert.Equal("Choose a body", picker.Title);
        Assert.Equal("Search bodies", picker.SearchPlaceholder);
        Assert.Equal("312 bodies", picker.CountText);
        picker.Search = "amber 10";
        Assert.Equal($"{picker.Rows.Count} of 312 bodies", picker.CountText);
        Assert.All(picker.Rows, r => Assert.Contains("Amber", r.Item.Label));
        Assert.Equal("Example body", stage.BodyCard.Name);
        Assert.Null(picker.EmptyText);

        picker.Search = "zzz";
        Assert.True(picker.IsEmpty);
        Assert.Equal("Nothing matches “zzz”. Try fewer letters.", picker.EmptyText);
        picker.CloseCommand.Execute(null);
        stage.BodyCard.IsPicking = true;
        Assert.Equal("", picker.Search);
        Assert.Equal(312, picker.Rows.Count);
    }

    [Fact]
    public void An_empty_library_and_a_library_being_read_say_so()
    {
        using var stage = new StudioStage(0);
        stage.FaceCard.IsPicking = true;
        Assert.Contains("You can use a folder", stage.FaceCard.Picker!.EmptyText);
        stage.FaceCard.Picker!.IsLoading = true;
        Assert.Equal("Reading your library…", stage.FaceCard.Picker!.EmptyText);
    }

    // ------------------------------ part strip ------------------------------

    [Fact]
    public void One_available_part_is_picked_at_a_time()
    {
        var picked = new List<string>();
        var strip = new StudioPartStripViewModel(p => picked.Add(p.Id));
        Assert.Null(strip.Selected);
        foreach (var part in strip.Parts)
            part.Show("ready");
        Assert.Equal(TextureSlots.Face, strip.Selected?.Id);
        strip.Select(TextureSlots.Torso);
        strip.Select(TextureSlots.Limbs);
        Assert.Equal(TextureSlots.Limbs, strip.Selected?.Id);
        Assert.Single(strip.Parts, p => p.IsSelected);
        Assert.Equal([TextureSlots.Torso, TextureSlots.Limbs], picked[^2..]);
    }

    [Fact]
    public void A_part_that_cannot_be_used_says_why_and_is_not_picked()
    {
        var strip = new StudioPartStripViewModel();
        strip.Select(TextureSlots.Torso);
        strip[TextureSlots.Torso].Block("not in this look");
        Assert.NotEqual(TextureSlots.Torso, strip.Selected?.Id);
        strip.Select(TextureSlots.Torso);
        Assert.NotEqual(TextureSlots.Torso, strip.Selected?.Id);
        Assert.Equal("Torso, not in this look", strip[TextureSlots.Torso].SpokenName);
        strip[TextureSlots.Torso].Show("5 found");
        Assert.True(strip[TextureSlots.Torso].IsAvailable);
    }

    // ------------------------------ picture ------------------------------

    [Fact]
    public void Nothing_loaded_says_what_to_do_and_shows_no_zoom()
    {
        var picture = new StudioPictureViewModel { EmptyTitle = "No look chosen yet", EmptyText = "Choose a look.", Zoom = 1 };
        Assert.False(picture.ShowsZoom);
        Assert.Equal("", picture.ZoomText);
        Assert.False(picture.ShowsToolbar);
        Assert.Equal("No look chosen yet", picture.MessageTitle);
        picture.IsLoading = true;
        Assert.Equal("Making the picture…", picture.MessageTitle);
        picture.IsLoading = false;
        picture.HasPicture = true;
        Assert.Equal("100%", picture.ZoomText);
        Assert.False(picture.ShowsMessage);
        picture.Problem = "The file can't be read.";
        Assert.True(picture.ShowsMessage);
        Assert.Equal("The file can't be read.", picture.MessageText);
    }

    [Fact]
    public void The_picture_follows_the_preview_and_the_preview_follows_the_picture() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        Assert.False(stage.SwapPicture.HasPicture);
        stage.SwapReady();
        StudioStage.Pump(stage.Preview.Pending);
        Assert.True(stage.SwapPicture.HasPicture);
        Assert.Equal(["Before / after", "Light it", "Neck border"], stage.SwapPicture.Views.Select(v => v.Label));
        Assert.Equal(["Colour", "Relief"], stage.SwapPicture.Maps.Select(m => m.Label));
        Assert.Equal(TextureSlots.Torso, stage.Preview.SelectedTile);

        stage.SwapPicture.Maps[1].IsSelected = true;
        Assert.Equal(TextureSlots.Normal, stage.Preview.SelectedMap);
        stage.SwapParts.Select(TextureSlots.Limbs);
        Assert.Equal(TextureSlots.Limbs, stage.Preview.SelectedTile);
        stage.SwapPicture.ShowView(PreviewModes.Relit);
        Assert.Equal(PreviewModes.Relit, stage.Preview.Mode);
        Assert.Empty(stage.SwapPicture.Maps);
        stage.Preview.SelectMode(PreviewModes.Compare);
        Assert.Equal(PreviewModes.Compare, stage.SwapPicture.Views.Single(v => v.IsSelected).Id);
    });

    [Fact]
    public void Finished_maps_is_a_view_only_after_a_run() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(3);
        stage.SwapReady();
        Assert.DoesNotContain(stage.SwapPicture.Views, v => v.Id == StudioPreviewPicture.ResultsView);
        stage.SwapDone();
        StudioStage.Pump(stage.Preview.Pending);
        stage.SwapPicture.ShowView(StudioPreviewPicture.ResultsView);
        Assert.Same(stage.Results, stage.SwapPicture.Content);
        Assert.False(stage.SwapPicture.ShowsZoom);
        stage.Results.Show([]);
        Assert.Same(stage.Preview, stage.SwapPicture.Content);
        Assert.DoesNotContain(stage.SwapPicture.Views, v => v.Id == StudioPreviewPicture.ResultsView);
    });

    // ------------------------------ bottom bar ------------------------------

    private static StudioActionBarViewModel Bar() => new(new StudioAction("Swap the body", Nothing), Nothing)
    {
        RunAgain = new StudioAction("Swap again", Nothing),
        Next = new StudioAction("Send to Skin Builder", Nothing),
        Extra = [new StudioAction("Find again", Nothing)],
        AfterRun = [new StudioAction("Open folder", Nothing)],
    };

    [Fact]
    public void The_main_button_runs_first_and_then_is_the_next_step()
    {
        var bar = Bar();
        bar.ShowReady();
        Assert.Equal(("Ready", StudioActionBarViewModel.SafeText), (bar.StatusText, bar.DetailText));
        Assert.Equal("Swap the body", bar.Primary.Label);
        Assert.Equal(["Find again"], bar.Secondary.Select(a => a.Label));
        bar.ShowDone("Done in 41 s.");
        Assert.Equal("Send to Skin Builder", bar.Primary.Label);
        Assert.Equal(["Open folder", "Find again", "Swap again"], bar.Secondary.Select(a => a.Label));
        bar.ShowReady();
        Assert.Equal("Swap the body", bar.Primary.Label);
    }

    [Fact]
    public void Running_shows_progress_and_stopping()
    {
        var bar = Bar();
        bar.ShowRunning("Matching the skin tone", 0.45);
        Assert.True(bar.IsRunning);
        Assert.False(bar.IsIndeterminate);
        Assert.Equal(45, bar.Percent, 6);
        bar.ShowRunning("Looking for spots");
        Assert.True(bar.IsIndeterminate);
        bar.ShowCancelling();
        Assert.True(bar.IsRunning);
        Assert.Equal("Stopping…", bar.StatusText);
        bar.ShowCancelled();
        Assert.False(bar.IsRunning);
        Assert.True(bar.CanPressPrimary);
    }

    [Fact]
    public void Problems_are_listed_and_the_rest_is_in_the_tooltip()
    {
        var bar = Bar();
        bar.ShowBlocked(["One.", "Two."]);
        Assert.False(bar.CanPressPrimary);
        Assert.Equal("One.\nTwo.", bar.DetailText.ReplaceLineEndings("\n"));
        Assert.Equal("Not ready yet\nOne.\nTwo.", bar.FullText);
        bar.ShowBlocked(["One.", "Two.", "Three.", "Four."]);
        Assert.DoesNotContain("Four.", bar.DetailText);
        Assert.Contains("Four.", bar.FullText);
        bar.ShowFailed("A picture can't be read.");
        Assert.True(bar.IsFailed);
        Assert.True(bar.CanPressPrimary);
    }

    // ------------------------------ results ------------------------------

    [Fact]
    public void Results_are_grouped_per_skin_with_plain_names() => StudioStage.OnSta(() =>
    {
        using var stage = new StudioStage(0);
        stage.Results.Show(stage.Files());
        Assert.Equal(["Example look", "Example look, second make-up"], stage.Results.Groups.Select(g => g.Skin));
        Assert.Equal(["16 maps", "4 maps"], stage.Results.Groups.Select(g => g.CountText));
        var first = stage.Results.Groups[0].Items[0];
        Assert.Equal(("Face", "Colour"), (first.Title, first.Detail));
        Assert.Equal("3", stage.Results.OthersCount);
        Assert.False(stage.Results.IsOtherOpen);
        first.OpenCommand.Execute(first.Path);
        Assert.Equal([first.Path], stage.Opened);
    });

    [Fact]
    public void A_runs_outputs_become_maps_and_other_files()
    {
        string[] outputs = [@"X:\out\faceD_0a1b2c3d.png", @"X:\out\torsoN_0a1b2c3d.png", @"X:\out\job.json", @"X:\out\report.txt"];
        var files = StudioResultFile.FromRun(SkinTrayTools.BodySwap, "Example look", @"X:\out", outputs,
            [new SkinTrayHint(outputs[0], TextureSlots.Face, TextureSlots.Diffuse), new SkinTrayHint(outputs[1], TextureSlots.Torso, TextureSlots.Normal)]);
        Assert.Equal(outputs.Order(), files.Select(f => f.Path).Order());
        Assert.Equal(2, files.Count(f => f.Kind is not null));
        Assert.All(files, f => Assert.Equal("Example look", f.Skin));
    }

    [Fact]
    public async Task Thumbnails_are_small_and_a_bad_file_gives_none()
    {
        using var stage = new StudioStage(0);
        var files = stage.Files();
        var good = await StudioThumbnails.LoadAsync(files[0].Path, 64, CancellationToken.None);
        Assert.Equal(64, Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(good).PixelWidth);
        Assert.True(good!.IsFrozen);
        Assert.Null(await StudioThumbnails.LoadAsync(files.First(f => !File.Exists(f.Path)).Path, 64, CancellationToken.None));
        var broken = Path.Combine(Path.GetDirectoryName(files[0].Path)!, "broken.png");
        File.WriteAllText(broken, "not a picture");
        Assert.Null(await StudioThumbnails.LoadAsync(broken, 64, CancellationToken.None));
    }

    [Theory]
    [InlineData("diffuse", "Colour")]
    [InlineData("normal", "Relief")]
    [InlineData("specular", "Shine")]
    [InlineData("gloss", "Gloss")]
    public void Maps_have_plain_names(string map, string name) => Assert.Equal(name, StudioNames.Map(map));

    [Fact]
    public void Other_files_say_what_they_are_for()
    {
        Assert.Equal("Copy of the settings", StudioNames.OtherFile(@"X:\out\job.json"));
        Assert.Equal("Report", StudioNames.OtherFile(@"X:\out\seam_report.json"));
        Assert.Equal("Picture for checking", StudioNames.OtherFile(@"X:\out\sheet.png"));
        Assert.Equal(@"Textures\Example", StudioNames.ShortFolder(@"X:\VaM\Textures\Example\"));
    }
}
