using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Daz;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>T9-1: the Texture Studio screen: pickers, tabs, route availability, source assignment, Save.</summary>
public class TextureStudioSectionTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private TextureStudioSectionViewModel Studio => _fixture.Studio;

    [Fact]
    public void The_look_picker_lists_presets_and_scenes_and_the_body_set_picker_every_set()
    {
        Assert.Equal(["Hana", "Tan"], Studio.Looks.Items.Select(i => i.Label));
        Assert.Equal(["Hana", "Skin", "Tan"], Studio.BodySets.Items.Select(i => i.Label));
        Assert.Equal(TextureSetKind.Folder, Studio.BodySets.Items.Single(i => i.Label == "Skin").Entry.Kind);
    }

    [Fact]
    public async Task Body_sets_list_favorites_first_and_keep_them_after_a_reload()
    {
        var tan = Studio.BodySets.Items.Single(i => i.Label == "Tan");
        tan.ToggleFavoriteCommand.Execute(null);

        Assert.Equal("Tan", Studio.BodySets.Items[0].Label);
        await Studio.ReloadAsync();
        Assert.Equal("Tan", Studio.BodySets.Items[0].Label);
        Assert.True(Studio.BodySets.Items[0].IsFavorite);
        Assert.True(_fixture.User.IsTextureSetFavorite(tan.Key));
    }

    [Fact]
    public void The_four_tabs_are_there_and_the_body_set_picker_shows_only_for_Body_swap()
    {
        Assert.Equal(["Body swap", "Cleanup", "Brows", "Convert"], Studio.Tabs.Select(t => t.Title));
        Assert.True(Studio.ShowsBodySet);

        Studio.SelectedTab = Studio.Brows;
        Assert.False(Studio.ShowsBodySet);
        Assert.True(Studio.ShowsPickers);

        Studio.SelectedTab = Studio.Convert;
        Assert.False(Studio.ShowsPickers);
    }

    [Fact]
    public void Without_a_pick_each_tab_says_what_is_missing_and_builds_no_job()
    {
        foreach (var tab in Studio.Tabs)
        {
            tab.Refresh();
            Assert.False(tab.CanBuild);
            Assert.Equal("", tab.JobJson);
            Assert.NotEmpty(tab.Problems);
            Assert.False(tab.SaveJobCommand.CanExecute(null));
        }
        Assert.Contains("Pick a look", Studio.BodySwap.ProblemsText);
        Assert.Contains("Pick a body set", Studio.BodySwap.ProblemsText);
        Assert.Contains("folder", Studio.Convert.ProblemsText);
    }

    [Fact]
    public void Each_tab_shows_its_route_from_the_DAZ_scan()
    {
        Assert.All(Studio.Tabs, t => Assert.True(Show(t).IsRouteAvailable, t.RouteText));

        Studio.SetDazScan(null);

        Assert.All(Studio.Tabs, t => Assert.False(Show(t).IsRouteAvailable));
        Assert.Contains("Looking for the DAZ files", Show(Studio.BodySwap).RouteText);
    }

    /// <summary>Selects a tab (which builds it again) and returns it.</summary>
    private StudioTabViewModel Show(StudioTabViewModel tab)
    {
        Studio.SelectedTab = tab;
        return tab;
    }

    [Fact]
    public void A_pick_rebuilds_only_the_tab_on_screen_and_another_tab_when_it_is_selected()
    {
        Studio.SelectedTab = Studio.Cleanup;
        _fixture.PickBoth();
        Assert.True(Studio.Cleanup.CanBuild, Studio.Cleanup.ProblemsText);
        Assert.False(Studio.Brows.CanBuild);

        Studio.SelectedTab = Studio.Brows;

        Assert.True(Studio.Brows.CanBuild, Studio.Brows.ProblemsText);
    }

    [Fact]
    public void A_job_the_runner_would_refuse_is_a_problem_not_a_job()
    {
        // The skin folder is the studio folder itself: the convert output (studio\convert\...) would be
        // inside an input's folder, which the job runner refuses (texture rule 1).
        Studio.SelectedTab = Studio.Convert;
        Studio.Convert.SourceFolder = SyntheticDaz.WriteSkin(_fixture.Paths.StudioFolder);
        Studio.Convert.SelectRoute("v4");

        Assert.False(Studio.Convert.CanBuild);
        Assert.Equal("", Studio.Convert.JobJson);
        Assert.Null(Studio.Convert.OutputFolder);
        Assert.Contains("input's folder", Studio.Convert.ProblemsText);
        Assert.False(Studio.Convert.SaveJobCommand.CanExecute(null));
    }

    [Fact]
    public async Task The_catalog_and_the_tabs_are_built_off_the_calling_thread()
    {
        using var other = new StudioFixture();
        using var gate = new ManualResetEventSlim();
        var studio = new TextureStudioSectionViewModel(() => { gate.Wait(TimeSpan.FromSeconds(30)); return other.Sets; }, other.User,
            (_, _) => Task.FromResult<ImageSource?>(null), other.Paths, work: StudioWork.Background);
        studio.SetDazScan(other.Daz);

        var reload = studio.ReloadAsync();
        Assert.False(reload.IsCompleted);
        Assert.True(studio.IsLoading);
        gate.Set();
        await reload;

        Assert.False(studio.IsLoading);
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;
        await studio.Cleanup.Pending;
        Assert.True(studio.Cleanup.CanBuild, studio.Cleanup.ProblemsText);
    }

    [Fact]
    public void Without_the_DAZ_files_the_route_names_the_product_and_no_job_is_built()
    {
        var empty = Directory.CreateDirectory(_fixture.Combine("EmptyDaz")).FullName;
        Studio.SetDazScan(DazLibraryScanner.Scan(empty));
        _fixture.PickBoth();
        Studio.Convert.SourceFolder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "V4"));
        Studio.Convert.SelectRoute("v4");

        foreach (var tab in Studio.Tabs)
        {
            Studio.SelectedTab = tab;
            Assert.False(tab.IsRouteAvailable);
            Assert.False(tab.CanBuild);
        }
        Assert.Contains("Genesis 2 Female Starter Essentials", Studio.Cleanup.RouteText);
        Assert.Contains(Studio.Cleanup.Sources, s => s.IsMissing && s.Role.StartsWith("Figure", StringComparison.Ordinal));
        Assert.Contains("Victoria 4 for Genesis 2 Female", Studio.Convert.RouteText);
        Assert.Contains("missing files", Studio.Convert.Routes.Single(r => r.Id == "v4").Label);
    }

    [Fact]
    public void Source_assignment_names_each_file_and_what_it_is_read_as()
    {
        _fixture.PickBoth();
        Studio.SelectedTab = Studio.BodySwap;

        var roles = Studio.BodySwap.Sources.Select(s => (s.Role, s.Value)).ToList();
        Assert.Contains(("Original torso diffuse", "torsoD.png  (256 px)"), roles);
        Assert.Contains(("New genitals diffuse", "genitalsD.png  (256 px)"), roles);
        Assert.Contains(("Figure (.dsf)", "Genesis2Female.dsf"), roles);
        Assert.Contains(Studio.BodySwap.Sources, s => s.Role == "UV set (.dsf)" && s.Detail!.EndsWith("Base Female.dsf", StringComparison.Ordinal));
    }

    [Fact]
    public void A_look_without_a_map_the_tab_needs_blocks_the_job_and_says_why()
    {
        // Tan has no face maps at all.
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Tan");
        Studio.SelectedTab = Studio.Brows;

        Assert.False(Studio.Brows.CanBuild);
        Assert.Contains("no face diffuse", Studio.Brows.ProblemsText);
        Assert.Contains(Studio.Brows.Sources, s => s.IsMissing && s.Value == "Tan has none");
    }

    [Fact]
    public void Body_swap_skips_a_tile_only_one_set_has()
    {
        // Tan as the look has torso, limbs and genitals; the "Skin" folder set has torso and limbs only, so genitals are skipped.
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Tan");
        Studio.BodySets.Selected = Studio.BodySets.Items.Single(i => i.Label == "Skin");
        Studio.SelectedTab = Studio.BodySwap;
        Studio.BodySwap.SeamOn = false; // the tone match alone: Tan has no face maps for the neck seam

        var job = JobFile.Parse(Studio.BodySwap.JobJson);
        Assert.Equal("torso,limbs", job.Parameters["tiles"]!.GetValue<string>());
        Assert.Contains(Studio.BodySwap.Sources, s => s.Role == "Genitals (skipped)");
    }

    [Fact]
    public void A_look_without_a_face_says_which_box_to_untick_instead_of_silently_blocking_run()
    {
        // Both steps are on by default; Tan as the look has no face maps for the neck seam.
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Tan");
        Studio.BodySets.Selected = Studio.BodySets.Items.Single(i => i.Label == "Skin");
        Studio.SelectedTab = Studio.BodySwap;

        Assert.False(Studio.BodySwap.CanBuild);
        Assert.Contains("untick Neck seam", Studio.BodySwap.ProblemsText);
        Studio.BodySwap.SelectDirection(BodySwapTabViewModel.DirectionFace);
        Assert.Contains("Body to the face's tone", Studio.BodySwap.ProblemsText);

        Studio.BodySwap.SelectDirection(BodySwapTabViewModel.DirectionBody);
        Studio.BodySwap.SeamOn = false;
        Assert.True(Studio.BodySwap.CanBuild, Studio.BodySwap.ProblemsText);
        Assert.Equal(ToneMatchJob.TypeName, JobFile.Parse(Studio.BodySwap.JobJson).Type);
    }

    [Fact]
    public void Picking_another_look_rebuilds_the_job()
    {
        _fixture.PickBoth();
        Studio.SelectedTab = Studio.Cleanup;
        Studio.Cleanup.SelectTile("torso");
        Assert.Contains("Kestrel.Hana.1.var", Studio.Cleanup.JobJson);

        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Tan");

        Assert.Contains("Moss.Tan.1.var", Studio.Cleanup.JobJson);
    }

    [Fact]
    public void Save_writes_the_job_into_the_staging_folder_once()
    {
        _fixture.PickBoth();
        Studio.SelectedTab = Studio.Cleanup;

        Studio.Cleanup.SaveJobCommand.Execute(null);

        var saved = Studio.Cleanup.SavedJobPath!;
        Assert.StartsWith(Path.Combine(_fixture.Paths.Roots.Staging, "studio", "jobs"), saved, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(@"cleanup_[0-9a-f]{8}\.json$", saved);
        Assert.Equal(Studio.Cleanup.JobJson, File.ReadAllText(saved));
        Assert.Contains(saved, Studio.Cleanup.Notice);
        JobRunner.Check(JobFile.Load(saved), Path.GetDirectoryName(saved)!);
    }

    [Fact]
    public void Convert_shows_the_file_assignment_and_needs_a_UV_set_for_the_g2f_route()
    {
        Studio.SelectedTab = Studio.Convert;
        Studio.Convert.SourceFolder = SyntheticDaz.WriteSkin(_fixture.Combine("skins", "Old Skin"));
        Studio.Convert.SelectRoute("v4");

        Assert.Equal("Old Skin", Studio.Convert.OutputName);
        Assert.Contains(Studio.Convert.Sources, s => s.Value == "skin_TORSO.png");
        Assert.True(Studio.Convert.CanBuild, Studio.Convert.ProblemsText);

        Studio.Convert.SelectRoute("g2f");
        Assert.True(Studio.Convert.NeedsUvSet);
        Assert.False(Studio.Convert.CanBuild);
        Assert.Contains("UV set", Studio.Convert.ProblemsText);
        Studio.Convert.SelectedUvSet = Studio.Convert.UvSets.Single(u => u.Name.EndsWith("Victoria 4", StringComparison.Ordinal));
        var job = JobFile.Parse(Studio.Convert.JobJson);
        Assert.EndsWith("Victoria 4.dsf", job.Parameters["uvSet"]!.GetValue<string>());
        JobRunner.Check(job, _fixture.Data);
    }

    [Fact]
    public void A_missing_skin_folder_is_a_problem_not_a_crash()
    {
        Studio.Convert.SourceFolder = _fixture.Combine("nowhere");

        Assert.False(Studio.Convert.CanBuild);
        Assert.Contains("doesn't exist", Studio.Convert.ProblemsText);
    }

    [Fact]
    public void The_review_area_shows_the_newest_sheet_in_the_tabs_output_folder()
    {
        _fixture.PickBoth();
        Studio.SelectedTab = Studio.Cleanup;
        Studio.Cleanup.SelectTile("face");
        Assert.False(Studio.Cleanup.HasReviewSheet);
        Assert.Contains("face_blemish_overlay", Studio.Cleanup.ReviewSheetText.Replace("<tile>", "face", StringComparison.Ordinal));

        Directory.CreateDirectory(Studio.Cleanup.OutputFolder!);
        var sheet = Path.Combine(Studio.Cleanup.OutputFolder!, "face_blemish_overlay_0123ab.png");
        File.WriteAllBytes(sheet, StudioFixture.Grey(32, 0.5f));
        Studio.Cleanup.Refresh();

        Assert.Equal(sheet, Studio.Cleanup.ReviewSheetPath);
        Assert.IsAssignableFrom<ImageSource>(Studio.Cleanup.ReviewSheet);
    }

    [Fact]
    public void A_sheet_from_another_look_or_option_is_never_shown()
    {
        _fixture.PickBoth();
        Studio.SelectedTab = Studio.Cleanup;
        Studio.Cleanup.SelectTile("torso");
        var hanaFolder = Studio.Cleanup.OutputFolder!;
        Directory.CreateDirectory(hanaFolder);
        File.WriteAllBytes(Path.Combine(hanaFolder, "torso_blemish_overlay_0123ab.png"), StudioFixture.Grey(32, 0.5f));
        Studio.Cleanup.Refresh();
        Assert.True(Studio.Cleanup.HasReviewSheet);

        // Another look: another job, another folder; Hana's sheet stays out of it.
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Tan");
        Assert.NotEqual(hanaFolder, Studio.Cleanup.OutputFolder);
        Assert.False(Studio.Cleanup.HasReviewSheet);

        // Back to Hana: her sheet again.
        Studio.Looks.Selected = Studio.Looks.Items.Single(i => i.Label == "Hana");
        Assert.Equal(hanaFolder, Studio.Cleanup.OutputFolder);
        Assert.True(Studio.Cleanup.HasReviewSheet);
    }

    [Fact]
    public void The_library_changing_rebuilds_the_sets_when_the_screen_shows()
    {
        var builds = 0;
        using var other = new StudioFixture();
        var studio = new TextureStudioSectionViewModel(() => { builds++; return other.Sets; }, other.User,
            (_, _) => Task.FromResult<ImageSource?>(null), other.Paths, work: StudioWork.Inline);
        Assert.Equal(0, builds);

        studio.OnActivated();
        Assert.Equal(1, builds);
        studio.OnActivated();
        Assert.Equal(1, builds);
        studio.Invalidate();
        studio.OnActivated();
        Assert.Equal(2, builds);
    }
}
