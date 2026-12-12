using System.Text;
using System.Windows.Automation;
using System.Windows.Controls;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.TextureStudio.Tabs;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Textures.Brows;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>U3-2: Brows on the new page: three things to do, no strip, the outline and the hair flow as pictures, and the bar's states.</summary>
public class BrowsTabLayoutTests
{
    /// <summary>Stands in for a brow job: detect and flow write a real sheet; remove writes a normal map, and does what the test says.</summary>
    private sealed class BrowJob(string type) : IJobHandler
    {
        public string Type => type;

        public string Then { get; set; } = "finish";

        public ManualResetEventSlim Wrote { get; } = new();

        public ManualResetEventSlim Release { get; } = new();

        public void Run(JobContext context)
        {
            var sheet = ImageIO.EncodePng(new PlanarImage(8, 8, 3));
            if (type == BrowDetectJob.TypeName)
            {
                context.Output.Write("face_brow_overlay", ".png", sheet);
                context.Output.Write("face_brow", ".json", Encoding.UTF8.GetBytes("""{ "resolution": 256, "brows": [ { "side": "L", "found": true, "samples": [ { "x": 140, "y": 90 }, { "x": 200, "y": 80 } ] } ] }"""));
                return;
            }
            if (type == BrowFlowJob.TypeName)
            {
                context.Output.Write("face_brow_flow_overlay", ".png", sheet);
                return;
            }
            context.Output.Write("face_normal_nobrows", ".png", sheet);
            Wrote.Set();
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
                    throw new JobException("brow-remove: the face normal map is damaged");
            }
        }
    }

    private static (StudioFixture Fixture, BrowJob Remove, BrowsTabViewModel Tab) Arranged(string then = "finish", bool pick = true)
    {
        var remove = new BrowJob(BrowRemoveJob.TypeName) { Then = then };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(new BrowJob(BrowDetectJob.TypeName)).Register(new BrowJob(BrowFlowJob.TypeName)).Register(remove));
        fixture.Studio.SelectedTab = fixture.Studio.Brows;
        _ = fixture.Studio.Brows.Page;
        if (pick)
        {
            fixture.PickBoth();
            StudioStage.Pump(fixture.Studio.Brows.Pending);
        }
        return (fixture, remove, fixture.Studio.Brows);
    }

    [Fact]
    public void Nothing_chosen_says_what_to_choose_and_there_is_no_strip() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(pick: false);
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        Assert.True(bar.IsBlocked);
        Assert.False(bar.CanPressPrimary);
        Assert.Equal("Run: find the brows", bar.Primary.Label);
        Assert.Equal("RunJob", bar.Primary.Id);
        // Brows are on the face only: no row of parts.
        Assert.Null(tab.Page.Parts);
        Assert.Equal("Work on the face of", tab.Page.SourceBar.Cards[0].Caption);
    });

    [Fact]
    public void Find_outlines_the_brows_and_makes_nothing_to_send() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var bar = tab.Page.ActionBar;
        var picture = (StudioPreviewPicture)tab.Page.Picture;
        Assert.Equal(StudioRunState.Ready, bar.State);
        Assert.Contains("brows", bar.StatusText);

        tab.RunAsync().Finish();
        StudioStage.Pump(tab.ResultPending);

        Assert.NotNull(tab.OutlineImage);
        Assert.NotNull(tab.FlowImage);
        Assert.Equal(StudioRunState.Ready, bar.State);
        Assert.Null(bar.Next);
        Assert.False(tab.Page.Results.HasResults);
        Assert.Equal(["outline", "flow"], picture.Views.Select(v => v.Id).Where(id => id is "outline" or "flow"));
        Assert.Equal("outline", picture.View);
        Assert.True(picture.ShowsContent);
    });

    [Fact]
    public void The_pictures_say_why_they_are_empty_before_Find_has_run() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var picture = (StudioPreviewPicture)tab.Page.Picture;

        picture.ShowView("outline");
        Assert.False(picture.ShowsContent);
        Assert.Contains("outlined here once you have found them", picture.MessageText);
        picture.ShowView("flow");
        Assert.Contains("hair flow is drawn when you find the brows", picture.MessageText);
    });

    [Fact]
    public void Removing_the_brows_runs_and_ends_with_the_send_step_and_the_face_before_and_after() => StudioStage.OnSta(() =>
    {
        var (fixture, remove, tab) = Arranged("gate");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;
        var picture = (StudioPreviewPicture)tab.Page.Picture;
        tab.SelectOperation(BrowsTabViewModel.Remove);
        StudioStage.Pump(tab.Pending);
        Assert.Equal("Run: remove the brows", bar.Primary.Label);
        Assert.Equal(PreviewModes.Compare, picture.View);
        Assert.Contains("normal map", ((BrowsPage)tab.Page).OperationHint);

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => remove.Wrote.IsSet);
        StudioStage.Pump();
        Assert.True(bar.IsRunning);
        Assert.All(tab.Page.SourceBar.Cards, c => Assert.False(c.CanChange));

        remove.Release.Set();
        run.Finish();

        Assert.True(bar.IsDone);
        Assert.True(tab.Page.Results.HasResults);
        Assert.Equal(tab.CanSendToSkinBuilder ? "SendToSkinBuilder" : "RunJob", bar.Primary.Id);
    });

    [Fact]
    public void Cancel_and_a_failure_are_told_in_the_bar() => StudioStage.OnSta(() =>
    {
        var (fixture, remove, tab) = Arranged("wait");
        using var _f = fixture;
        tab.SelectOperation(BrowsTabViewModel.Remove);
        StudioStage.Pump(tab.Pending);
        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => remove.Wrote.IsSet);
        tab.CancelCommand.Execute(null);
        run.Finish();
        Assert.Equal(StudioRunState.Cancelled, tab.Page.ActionBar.State);

        remove.Then = "fail";
        tab.SelectOperation(BrowsTabViewModel.Generate);
        StudioStage.Pump(tab.Pending);
        tab.RunAsync().Finish();
        Assert.True(tab.Page.ActionBar.IsFailed);
        Assert.Contains("normal map is damaged", tab.Page.ActionBar.DetailText);
    });

    [Fact]
    public void Another_operation_after_a_run_puts_the_bar_back_and_a_look_changed_during_a_run_is_not_the_run() => StudioStage.OnSta(() =>
    {
        var (fixture, remove, tab) = Arranged("gate");
        using var _f = fixture;
        tab.SelectOperation(BrowsTabViewModel.Remove);
        StudioStage.Pump(tab.Pending);
        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => remove.Wrote.IsSet);
        tab.SelectOperation(BrowsTabViewModel.Generate);
        remove.Release.Set();
        run.Finish();

        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
    });

    [Fact]
    public void The_looks_hidden_on_this_tab_are_told_in_the_picker() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var card = tab.Page.SourceBar.Cards[0];

        // The fixture has two looks; Tan has no face map, so it is hidden here.
        Assert.True(tab.HasLookListNote);
        card.ChangeCommand.Execute(null);
        var picker = tab.Page.SourceBar.OpenPicker;
        Assert.NotNull(picker);
        Assert.True(picker!.HasHidden);
        Assert.Contains("without a face colour map", picker.HiddenText);
    });

    [Fact]
    public void A_job_in_another_tab_makes_Brows_wait_with_a_reason() => StudioStage.OnSta(() =>
    {
        var other = new FakeJob(CleanupTabViewModel.CleanJobType) { Then = "gate" };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(other).Register(new BrowJob(BrowDetectJob.TypeName)).Register(new BrowJob(BrowFlowJob.TypeName)));
        using var _f = fixture;
        fixture.PickBoth();
        var cleanup = fixture.Studio.Cleanup;
        fixture.Studio.SelectedTab = cleanup;
        cleanup.SelectTile("face");
        StudioStage.Pump(cleanup.Pending);
        fixture.Studio.SelectedTab = fixture.Studio.Brows;
        _ = fixture.Studio.Brows.Page;
        StudioStage.Pump(fixture.Studio.Brows.Pending);

        var run = cleanup.RunAsync();
        TabTestExtensions.PumpUntil(() => other.Wrote.IsSet);
        StudioStage.Pump();

        Assert.True(fixture.Studio.Brows.Page.ActionBar.IsWaiting);
        other.Release.Set();
        run.Finish();
    });

    [Fact]
    public void Every_control_of_the_old_tab_is_on_the_page_and_its_binding_works() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        tab.RunAsync().Finish();
        StudioStage.Pump(tab.ResultPending);
        using var host = new TabHost(fixture);
        host.Layout(1600, 1000);
        foreach (var fold in StudioStage.Find<StudioFold>(host.Root))
            fold.IsExpanded = true;
        host.Layout(1600, 1000);

        var elements = StudioStage.Find<System.Windows.FrameworkElement>(host.Root).ToList();
        string Id(System.Windows.FrameworkElement e) => AutomationProperties.GetAutomationId(e);
        foreach (var id in new[] { "RunJob", "BrowsOperations", "JobJson" })
            Assert.Contains(elements, e => Id(e) == id);
        var operations = elements.OfType<StudioChoiceList>().First(l => Id(l) == "BrowsOperations");
        Assert.Equal(3, operations.Items.Count);
        Assert.Contains(elements.OfType<Image>(), i => AutomationProperties.GetName(i) == "Brows found" && i.Source is not null);

        tab.SelectOperation(BrowsTabViewModel.Generate);
        Assert.Equal(BrowsTabViewModel.Generate, tab.Operation);
        Assert.Empty(host.BindingErrors);
    });
}
