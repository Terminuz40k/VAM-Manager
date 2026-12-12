using System.Windows.Automation;
using System.Windows.Controls;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.TextureStudio.Tabs;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>U3-2: Cleanup on the new page: the bar's states, the parts, the Spots view, and every control of the old tab in the real screen.</summary>
public class CleanupTabLayoutTests
{
    /// <summary>The clean job: a find run writes the spot list (as the stand-in of the older tests does); a clean run does what the test says.</summary>
    private sealed class CleanJob : IJobHandler
    {
        private readonly CleanupReviewTests.FakeClean _find = new();

        public string Type => CleanupTabViewModel.CleanJobType;

        public string Then { get; set; } = "finish";

        public ManualResetEventSlim Cleaning { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public int Finds { get; private set; }

        public void Run(JobContext context)
        {
            if (context.Parameters.GetBool("detectOnly", false))
            {
                Finds++;
                _find.Run(context);
                return;
            }
            _find.Run(context);
            Cleaning.Set();
            switch (Then)
            {
                case "gate":
                    Release.Wait(TimeSpan.FromSeconds(30));
                    break;
                case "wait":
                    for (var i = 0; i < 3000; i++)
                    {
                        context.Report("Working");
                        Thread.Sleep(10);
                    }
                    throw new InvalidOperationException("never cancelled");
                case "fail":
                    throw new JobException("clean: the tile is damaged");
            }
        }
    }

    private static (StudioFixture Fixture, CleanJob Job, CleanupTabViewModel Tab) Arranged(string then = "finish", bool pick = true)
    {
        var job = new CleanJob { Then = then };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(job));
        fixture.Studio.SelectedTab = fixture.Studio.Cleanup;
        _ = fixture.Studio.Cleanup.Page;
        if (pick)
        {
            fixture.PickBoth();
            fixture.Studio.Cleanup.SelectTile("face");
            StudioStage.Pump(fixture.Studio.Cleanup.Pending);
        }
        return (fixture, job, fixture.Studio.Cleanup);
    }

    private static void Find(CleanupTabViewModel tab)
    {
        tab.RunAsync().Finish();
        StudioStage.Pump(tab.Pending);
    }

    [Fact]
    public void Nothing_chosen_says_what_to_choose_and_every_part_says_why_it_is_off() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(pick: false);
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        Assert.True(bar.IsBlocked);
        Assert.False(bar.CanPressPrimary);
        Assert.Equal("Find spots", bar.Primary.Label);
        Assert.Equal("CleanupRun", bar.Primary.Id);
        Assert.All(tab.Page.Parts!.Parts, p => Assert.Equal("no look yet", p.Status));
    });

    [Fact]
    public void Ready_finds_first_then_the_same_button_cleans_and_Find_again_appears() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged();
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        Assert.Equal(StudioRunState.Ready, bar.State);
        Assert.Equal("Find spots", bar.Primary.Label);
        Assert.Empty(bar.Extra);

        Find(tab);

        // Finding makes nothing to send: no Done, no Send; the bar is ready again, now to clean.
        Assert.Equal(StudioRunState.Ready, bar.State);
        Assert.Null(bar.Next);
        Assert.Equal("Clean the face", bar.Primary.Label);
        Assert.Contains("4 spots found", bar.StatusText);
        Assert.Equal(["Find again"], bar.Extra.Select(a => a.Label));
        Assert.Equal("4 found", tab.Page.Parts![TextureSlots.Face].Status);
        Assert.Equal(1, job.Finds);
        Assert.False(tab.Page.Results.HasResults);
    });

    [Fact]
    public void Find_again_puts_the_spots_away_and_finds_them_anew() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged();
        using var _f = fixture;
        Find(tab);

        tab.FindAgainCommand.Execute(null);
        TabTestExtensions.PumpUntil(() => job.Finds == 2 && !tab.IsRunActive);
        StudioStage.Pump(tab.Pending);

        Assert.Equal(2, job.Finds);
        Assert.True(tab.IsReviewing);
        Assert.Equal(4, tab.Candidates.Count);
    });

    [Fact]
    public void A_clean_shows_running_then_done_with_four_buttons_and_the_send_step() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("gate");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;
        Find(tab);

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Cleaning.IsSet);
        StudioStage.Pump();

        Assert.True(bar.IsRunning);
        Assert.All(tab.Page.SourceBar.Cards, c => Assert.False(c.CanChange));
        Assert.Equal("CancelJob", bar.CancelAction.Id);

        job.Release.Set();
        run.Finish();

        Assert.True(bar.IsDone);
        Assert.StartsWith("Done in ", bar.StatusText);
        Assert.Equal("Clean again", bar.RunAgain!.Label);
        Assert.Equal(["Find again"], bar.Extra.Select(a => a.Label));
        Assert.Contains(bar.Secondary, a => a.Label == "Open folder");
        Assert.Equal(tab.CanSendToSkinBuilder ? "SendToSkinBuilder" : "CleanupRun", bar.Primary.Id);
        Assert.True(tab.Page.Results.HasResults);
    });

    [Fact]
    public void Cancel_stops_a_clean_and_the_bar_says_so() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("wait");
        using var _f = fixture;
        Find(tab);

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Cleaning.IsSet);
        tab.CancelCommand.Execute(null);
        StudioStage.Pump();
        Assert.Equal(StudioRunState.Cancelling, tab.Page.ActionBar.State);
        run.Finish();

        Assert.Equal(StudioRunState.Cancelled, tab.Page.ActionBar.State);
        Assert.False(tab.Page.Results.HasResults);
        Assert.Equal("Clean the face", tab.Page.ActionBar.Primary.Label);
    });

    [Fact]
    public void A_failed_clean_says_why_and_another_tile_clears_it() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged("fail");
        using var _f = fixture;
        Find(tab);

        tab.RunAsync().Finish();

        Assert.True(tab.Page.ActionBar.IsFailed);
        Assert.Contains("tile is damaged", tab.Page.ActionBar.DetailText);

        tab.Candidates[0].IsEnabled = false;
        StudioStage.Pump(tab.Pending);

        Assert.Equal(StudioRunState.Ready, tab.Page.ActionBar.State);
    });

    [Fact]
    public void Another_tile_after_a_clean_puts_the_bar_back_and_clears_the_results() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        Find(tab);
        tab.RunAsync().Finish();
        Assert.True(tab.Page.ActionBar.IsDone);

        tab.Page.Parts![TextureSlots.Limbs].IsSelected = true;
        StudioStage.Pump(tab.Pending);

        Assert.Equal("limbs", tab.Tile);
        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
    });

    [Fact]
    public void A_look_changed_during_a_clean_is_not_taken_for_the_run() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("gate");
        using var _f = fixture;
        Find(tab);
        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Cleaning.IsSet);

        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        job.Release.Set();
        run.Finish();

        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
    });

    [Fact]
    public void A_folder_for_the_look_shows_on_the_card_and_Back_returns_to_the_library_look() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var folder = Directory.CreateDirectory(fixture.Combine("maps", "Own skin")).FullName;
        foreach (var (name, seed) in new[] { ("FaceD.png", 1), ("TorsoD.png", 2) })
            File.WriteAllBytes(Path.Combine(folder, name), StudioFixture.Skin(256, 0.8f, 0.6f, 0.5f, seed));
        var card = tab.Page.SourceBar.Cards[0];
        Assert.Equal("Working on", card.Caption);
        var before = fixture.Studio.Looks.Selected;

        StudioStage.Pump(fixture.Studio.LookMaps.UseFolderAsync(folder));
        StudioStage.Pump(tab.Pending);
        Assert.Equal(folder, card.Folder);
        Assert.True(card.CanGoBack);

        card.BackToLibraryCommand.Execute(null);
        StudioStage.Pump(tab.Pending);
        Assert.Null(card.Folder);
        Assert.Equal(before?.Key, fixture.Studio.Looks.Selected?.Key);
    });

    [Fact]
    public void The_strip_and_the_picture_follow_each_other_and_the_spots_view_is_the_first_with_its_own_zoom() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var picture = (StudioPreviewPicture)tab.Page.Picture;

        Assert.Equal("spots", picture.Views[0].Id);
        Assert.Equal("spots", picture.View);
        tab.Page.Parts![TextureSlots.Torso].IsSelected = true;
        Assert.Equal("torso", tab.Tile);
        tab.SelectTile("face");
        Assert.True(tab.Page.Parts[TextureSlots.Face].IsSelected);

        // Zoom 1 to 32 in steps of two, from the picture's buttons; the wheel's value comes back to the view.
        Assert.Equal(1, picture.Zoom);
        picture.ZoomInCommand.Execute(null);
        Assert.Equal(2, tab.Zoom);
        for (var i = 0; i < 8; i++)
            picture.ZoomInCommand.Execute(null);
        Assert.Equal(CleanupTabViewModel.MaxZoom, tab.Zoom);
        tab.Zoom = 4;
        Assert.Equal(4, picture.Zoom);
        picture.FitCommand.Execute(null);
        Assert.Equal(1, tab.Zoom);
    });

    [Fact]
    public void A_job_running_in_another_tab_makes_Cleanup_wait_with_a_reason() => StudioStage.OnSta(() =>
    {
        var other = new FakeJob(BodySwapJob.TypeName) { Then = "gate" };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(other).Register(new CleanJob()));
        using var _f = fixture;
        fixture.PickBoth();
        var cleanup = fixture.Studio.Cleanup;
        fixture.Studio.SelectedTab = cleanup;
        _ = cleanup.Page;
        cleanup.SelectTile("face");
        StudioStage.Pump(cleanup.Pending);
        var swap = fixture.Studio.BodySwap;
        fixture.Studio.SelectedTab = swap;
        StudioStage.Pump(swap.Pending);

        var run = swap.RunAsync();
        TabTestExtensions.PumpUntil(() => other.Wrote.IsSet);
        StudioStage.Pump();

        Assert.True(cleanup.Page.ActionBar.IsWaiting);
        Assert.False(cleanup.Page.ActionBar.CanPressPrimary);
        other.Release.Set();
        run.Finish();
        Assert.Equal(StudioRunState.Ready, cleanup.Page.ActionBar.State);
    });

    [Fact]
    public void Every_control_of_the_old_tab_is_on_the_page_and_its_binding_works() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        Find(tab);
        using var host = new TabHost(fixture);
        host.Layout(1600, 1000);
        foreach (var fold in StudioStage.Find<StudioFold>(host.Root))
            fold.IsExpanded = true;
        host.Layout(1600, 1000);

        var elements = StudioStage.Find<System.Windows.FrameworkElement>(host.Root).ToList();
        string Id(System.Windows.FrameworkElement e) => AutomationProperties.GetAutomationId(e);
        foreach (var id in new[] { "CleanupRun", "CleanupSensitivity", "CleanupTools", "CleanupReset", "CleanupSpots", "CleanupSummary", "CleanupTile", "CleanupFindAgain" })
            Assert.Contains(elements, e => Id(e) == id);

        // Sensitivity snaps to tenths, as before.
        var sensitivity = elements.OfType<Slider>().First(s => Id(s) == "CleanupSensitivity");
        Assert.True(sensitivity.IsSnapToTickEnabled);
        Assert.Equal(0.1, sensitivity.TickFrequency, 3);

        // The spot list holds the spots, and a spot ticked off there is out of the job.
        var spots = elements.OfType<StudioSpotList>().Single();
        Assert.Equal(4, spots.Items.Count);
        tab.Candidates[0].IsEnabled = false;
        Assert.StartsWith("4 spots found: 3 will be cleaned", tab.SummaryText);

        // The brush tools come as a list of six, in plain words.
        var tools = elements.OfType<StudioChoiceList>().First(l => Id(l) == "CleanupTools");
        Assert.Equal(["Pick spots", "Paint to fix", "Protect", "Mark hair", "Copy from", "Eraser"], tools.Items.OfType<StudioToolChoice>().Select(c => c.Choice.Label));
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        host.Layout(1600, 1000);
        var brush = StudioStage.Find<System.Windows.FrameworkElement>(host.Root).OfType<Slider>().First(s => AutomationProperties.GetName(s) == "Brush size");
        Assert.True(StudioStage.IsShown(brush));
        Assert.True(StudioStage.IsShown(StudioStage.Find<System.Windows.FrameworkElement>(host.Root).First(e => Id(e) == "CleanupMirror")));
        brush.Value = 40;
        Assert.Equal(40, tab.BrushSize);

        Assert.Empty(host.BindingErrors);
    });
}
