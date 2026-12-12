using System.Windows.Automation;
using System.Windows.Controls;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.TextureStudio.Tabs;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Fixtures;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>U3-2: Convert on the new page: the folder card, the bar's states, the parts, the whole-set list as a picture view.</summary>
public class ConvertTabLayoutTests
{
    private static (StudioFixture Fixture, FakeJob Job, ConvertTabViewModel Tab) Arranged(string then = "finish", bool folder = true)
    {
        var job = new FakeJob(ConvertJob.TypeName) { Then = then };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(job));
        var tab = fixture.Studio.Convert;
        fixture.Studio.SelectedTab = tab;
        _ = tab.Page;
        tab.SelectRoute("v4");
        tab.Resolution = 2048;
        if (folder)
            tab.SourceFolder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Own Skin"));
        StudioStage.Pump(tab.Pending);
        return (fixture, job, tab);
    }

    [Fact]
    public void Nothing_chosen_says_what_to_choose_and_the_parts_are_unknown_until_a_run() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(folder: false);
        using var _f = fixture;
        var bar = tab.Page.ActionBar;
        var card = tab.Page.SourceBar.Cards[0];

        Assert.True(bar.IsBlocked);
        Assert.Contains("folder", bar.DetailText);
        Assert.Equal("Convert the skin", bar.Primary.Label);
        Assert.Equal("RunJob", bar.Primary.Id);
        Assert.False(card.HasLibrary);
        Assert.Equal(["Browse…", "Package…"], card.Actions.Select(a => a.Label));
        Assert.All(tab.Page.Parts!.Parts, p => Assert.False(p.IsAvailable));
        Assert.All(tab.Page.Parts!.Parts, p => Assert.Equal("made when you convert", p.Status));
    });

    [Fact]
    public void A_folder_is_ready_and_shows_on_the_card_and_Package_is_for_a_whole_set_only() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var card = tab.Page.SourceBar.Cards[0];

        Assert.Equal(StudioRunState.Ready, tab.Page.ActionBar.State);
        Assert.Equal("Own Skin", card.Name);
        Assert.StartsWith("From the folder", card.Detail);
        var package = card.Actions[1];
        Assert.False(package.Command.CanExecute(null));

        tab.SelectMode(ConvertTabViewModel.WholeSetMode);
        StudioStage.Pump(tab.SetList.Pending);
        StudioStage.Pump(tab.Pending);

        Assert.Equal("Convert the set", tab.Page.ActionBar.Primary.Label);
        Assert.Contains("3 pictures", card.Detail);
        var picture = (StudioPreviewPicture)tab.Page.Picture;
        Assert.Equal("set", picture.View);
        Assert.Equal("set", picture.Views[0].Id);
    });

    [Fact]
    public void A_folder_that_is_gone_is_told_on_the_card() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(folder: false);
        using var _f = fixture;
        tab.SourceFolder = fixture.Combine("skins", "Nowhere");
        StudioStage.Pump(tab.Pending);

        var card = tab.Page.SourceBar.Cards[0];
        Assert.True(card.HasProblem);
        Assert.True(tab.Page.ActionBar.IsBlocked);
    });

    [Fact]
    public void A_run_locks_the_card_then_is_done_with_the_results_and_the_send_step() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("gate");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Wrote.IsSet);
        StudioStage.Pump();
        Assert.True(bar.IsRunning);
        Assert.False(tab.Page.SourceBar.Cards[0].CanChange);
        Assert.Equal("CancelJob", bar.CancelAction.Id);

        job.Release.Set();
        run.Finish();

        Assert.True(bar.IsDone);
        Assert.True(tab.Page.Results.HasResults);
        Assert.True(tab.Page.SourceBar.Cards[0].CanChange);
        Assert.Equal(tab.CanSendToSkinBuilder ? "SendToSkinBuilder" : "RunJob", bar.Primary.Id);
    });

    [Fact]
    public void Cancel_and_a_failed_run_are_told_in_the_bar() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("wait");
        using var _f = fixture;
        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Wrote.IsSet);
        tab.CancelCommand.Execute(null);
        run.Finish();
        Assert.Equal(StudioRunState.Cancelled, tab.Page.ActionBar.State);
        Assert.False(tab.Page.Results.HasResults);

        job.Then = "fail";
        tab.Resolution = 4096;
        StudioStage.Pump(tab.Pending);
        tab.RunAsync().Finish();
        Assert.True(tab.Page.ActionBar.IsFailed);
        Assert.Contains("damaged", tab.Page.ActionBar.DetailText);
    });

    [Fact]
    public void Another_folder_after_a_run_puts_the_bar_back_and_the_history_belongs_to_the_folder() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        tab.RunAsync().Finish();
        Assert.True(tab.Page.ActionBar.IsDone);
        Assert.Single(tab.History);

        tab.SourceFolder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Second Skin"));
        StudioStage.Pump(tab.Pending);

        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
        Assert.Equal("Second Skin", tab.Page.SourceBar.Cards[0].Name);
    });

    [Fact]
    public void A_job_in_another_tab_makes_Convert_wait_with_a_reason() => StudioStage.OnSta(() =>
    {
        var other = new FakeJob(CleanupTabViewModel.CleanJobType) { Then = "gate" };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(other).Register(new FakeJob(ConvertJob.TypeName)));
        using var _f = fixture;
        fixture.PickBoth();
        var cleanup = fixture.Studio.Cleanup;
        fixture.Studio.SelectedTab = cleanup;
        cleanup.SelectTile("face");
        StudioStage.Pump(cleanup.Pending);
        var tab = fixture.Studio.Convert;
        fixture.Studio.SelectedTab = tab;
        _ = tab.Page;
        tab.SelectRoute("v4");
        tab.SourceFolder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Own Skin"));
        StudioStage.Pump(tab.Pending);

        var run = cleanup.RunAsync();
        TabTestExtensions.PumpUntil(() => other.Wrote.IsSet);
        StudioStage.Pump();

        Assert.True(tab.Page.ActionBar.IsWaiting);
        other.Release.Set();
        run.Finish();
    });

    [Fact]
    public void Every_control_of_the_old_tab_is_on_the_page_and_its_binding_works() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        tab.SelectMode(ConvertTabViewModel.WholeSetMode);
        StudioStage.Pump(tab.SetList.Pending);
        StudioStage.Pump(tab.Pending);
        using var host = new TabHost(fixture);
        host.Layout(1600, 1000);
        foreach (var fold in StudioStage.Find<StudioFold>(host.Root))
            fold.IsExpanded = true;
        host.Layout(1600, 1000);

        var elements = StudioStage.Find<System.Windows.FrameworkElement>(host.Root).ToList();
        string Id(System.Windows.FrameworkElement e) => AutomationProperties.GetAutomationId(e);
        foreach (var id in new[] { "RunJob", "ConvertMode", "SkinFolder", "ConvertRoute", "SetStatus", "SetReset", "SetImages", "JobJson", "ConvertBrowse", "ConvertPackage" })
            Assert.Contains(elements, e => Id(e) == id);
        Assert.Contains(elements.OfType<ComboBox>(), c => AutomationProperties.GetName(c) == "Tile size");
        Assert.Contains(elements.OfType<ComboBox>(), c => AutomationProperties.GetName(c).StartsWith("Class of ", StringComparison.Ordinal));

        // The set's rows are in a virtualising list in the picture area, one class picker each.
        var images = elements.OfType<ListBox>().First(l => Id(l) == "SetImages");
        Assert.Equal(3, images.Items.Count);
        var folder = elements.OfType<TextBox>().First(t => Id(t) == "SkinFolder");
        Assert.Equal(tab.SourceFolder, folder.Text);

        Assert.Empty(host.BindingErrors);
    });
}
