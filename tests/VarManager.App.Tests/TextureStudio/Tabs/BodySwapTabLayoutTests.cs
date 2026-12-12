using System.Windows.Controls;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.Tests.TextureStudio.Layout;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>U3-2: Body swap on the new page: the bar's states, the cards, the parts and the settings in the real screen.</summary>
public class BodySwapTabLayoutTests
{
    private static (StudioFixture Fixture, FakeJob Job, BodySwapTabViewModel Tab) Arranged(string then = "finish", bool pick = true, bool genitals = false)
    {
        var job = new FakeJob(BodySwapJob.TypeName) { Then = then };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(job), lookGenitals: genitals || true);
        fixture.Studio.SelectedTab = fixture.Studio.BodySwap;
        // The screen makes the page when the tab is first shown, before any run.
        _ = fixture.Studio.BodySwap.Page;
        if (pick)
            fixture.PickBoth();
        return (fixture, job, fixture.Studio.BodySwap);
    }

    [Fact]
    public void Nothing_chosen_says_what_to_choose_and_every_part_says_why_it_is_off() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(pick: false);
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        Assert.True(bar.IsBlocked);
        Assert.Contains("Pick a look", bar.DetailText);
        Assert.False(bar.CanPressPrimary);
        Assert.Equal("Swap the body", bar.Primary.Label);
        Assert.Equal("RunJob", bar.Primary.Id);
        Assert.All(tab.Page.Parts!.Parts, p => Assert.False(p.IsAvailable));
        Assert.All(tab.Page.Parts!.Parts, p => Assert.Equal("no look yet", p.Status));
    });

    [Fact]
    public void A_job_that_can_run_is_ready_and_a_missing_body_blocks_it_with_the_reason() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged(pick: false);
        using var _f = fixture;
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        StudioStage.Pump(tab.Pending);

        Assert.True(tab.Page.ActionBar.IsBlocked);
        Assert.Contains("body", tab.Page.ActionBar.DetailText, StringComparison.OrdinalIgnoreCase);

        fixture.Studio.BodySets.Selected = fixture.Studio.BodySets.Items.Single(i => i.Label == "Tan");
        StudioStage.Pump(tab.Pending);

        Assert.Equal(StudioRunState.Ready, tab.Page.ActionBar.State);
        Assert.True(tab.Page.ActionBar.CanPressPrimary);
        Assert.True(tab.RunCommand.CanExecute(null));
        Assert.Equal(tab.RunCommand, tab.Page.ActionBar.Primary.Command);
    });

    [Fact]
    public void A_run_shows_running_and_locks_the_cards_then_done_with_the_next_step() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("gate");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Wrote.IsSet);
        StudioStage.Pump();

        Assert.True(bar.IsRunning);
        Assert.Equal("Working…", bar.StatusText);
        Assert.Equal("CancelJob", bar.CancelAction.Id);
        Assert.All(tab.Page.SourceBar.Cards, c => Assert.False(c.CanChange));
        Assert.All(tab.Page.SourceBar.Cards, c => Assert.False(c.ChangeCommand.CanExecute(null)));
        Assert.False(tab.Page.SourceBar.Cards[0].BackToLibraryCommand.CanExecute(null));

        job.Release.Set();
        run.Finish();

        Assert.True(bar.IsDone);
        Assert.StartsWith("Done in ", bar.StatusText);
        Assert.All(tab.Page.SourceBar.Cards, c => Assert.True(c.CanChange));
        Assert.True(tab.Page.Results.HasResults);
        // One orange button: the next step when there is something to send, the run otherwise.
        Assert.Equal(tab.CanSendToSkinBuilder ? "SendToSkinBuilder" : "RunJob", bar.Primary.Id);
        Assert.Contains(tab.Page.ActionBar.Secondary, a => a.Label == "Open folder");
    });

    [Fact]
    public void Cancel_stops_the_run_and_the_bar_says_nothing_was_kept() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("wait");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Wrote.IsSet);
        tab.CancelCommand.Execute(null);
        StudioStage.Pump();
        Assert.Equal(StudioRunState.Cancelling, bar.State);

        run.Finish();

        Assert.Equal(StudioRunState.Cancelled, bar.State);
        Assert.Equal("Stopped", bar.StatusText);
        Assert.Contains("Nothing", bar.DetailText);
        Assert.False(tab.Page.Results.HasResults);
        Assert.Equal("Swap the body", bar.Primary.Label);
    });

    [Fact]
    public void A_failed_run_says_why_in_the_bar_and_a_new_choice_clears_it() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged("fail");
        using var _f = fixture;
        var bar = tab.Page.ActionBar;

        tab.RunAsync().Finish();

        Assert.True(bar.IsFailed);
        Assert.Contains("second tile is damaged", bar.DetailText);
        Assert.Equal("Swap the body", bar.Primary.Label);

        tab.Strength = 0.5;
        StudioStage.Pump(tab.Pending);

        Assert.Equal(StudioRunState.Ready, bar.State);
    });

    [Fact]
    public void Another_look_after_a_run_puts_the_bar_back_to_ready_and_clears_the_results() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        tab.RunAsync().Finish();
        Assert.True(tab.Page.ActionBar.IsDone);

        fixture.Studio.BodySets.Selected = fixture.Studio.BodySets.Items.First(i => i.Label != "Tan" && i.Label != "Hana");
        StudioStage.Pump(tab.Pending);

        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
        Assert.Null(tab.Page.ActionBar.Next);
    });

    [Fact]
    public void A_look_changed_while_a_run_goes_on_is_not_taken_for_the_run() => StudioStage.OnSta(() =>
    {
        var (fixture, job, tab) = Arranged("gate");
        using var _f = fixture;
        var run = tab.RunAsync();
        TabTestExtensions.PumpUntil(() => job.Wrote.IsSet);

        // The cards are locked, so this can only come from elsewhere (another tab's card on the same list).
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        job.Release.Set();
        run.Finish();

        Assert.False(tab.Page.ActionBar.IsDone);
        Assert.False(tab.Page.Results.HasResults);
    });

    [Fact]
    public void A_folder_used_for_the_look_shows_on_the_card_and_Back_returns_to_the_library_look() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var folder = Directory.CreateDirectory(fixture.Combine("maps", "Own skin")).FullName;
        foreach (var (name, seed) in new[] { ("FaceD.png", 1), ("TorsoD.png", 2) })
            File.WriteAllBytes(Path.Combine(folder, name), StudioFixture.Skin(256, 0.8f, 0.6f, 0.5f, seed));
        var card = tab.Page.SourceBar.Cards[0];
        var before = fixture.Studio.Looks.Selected;

        StudioStage.Pump(fixture.Studio.LookMaps.UseFolderAsync(folder));
        StudioStage.Pump(tab.Pending);

        Assert.Equal(folder, card.Folder);
        Assert.True(card.CanGoBack);
        Assert.Contains("Own skin", card.Name);

        card.BackToLibraryCommand.Execute(null);
        StudioStage.Pump(tab.Pending);

        Assert.Null(card.Folder);
        Assert.Equal(before?.Key, fixture.Studio.Looks.Selected?.Key);
        Assert.False(fixture.Studio.LookMaps.HasLoose);
    });

    [Fact]
    public void The_part_strip_and_the_picture_follow_each_other_and_a_missing_part_says_why() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var strip = tab.Page.Parts!;

        strip.Parts.First(p => p.Id == TextureSlots.Limbs).IsSelected = true;
        StudioStage.Pump(tab.Preview.Pending);

        Assert.Equal(TextureSlots.Limbs, tab.Preview.SelectedTile);
        Assert.Equal("stays", strip[TextureSlots.Face].Status);
        Assert.Equal("will change", strip[TextureSlots.Torso].Status);

        // A body that is only a folder of maps: no genitals in it, and none in a look without them.
        var (fixture2, _, tab2) = Arranged(pick: false, genitals: false);
        using var _f2 = fixture2;
        fixture2.Studio.Looks.Selected = fixture2.Studio.Looks.Items.Single(i => i.Label == "Hana");
        fixture2.Studio.BodySets.Selected = fixture2.Studio.BodySets.Items.First(i => i.Label != "Tan" && i.Label != "Hana");
        StudioStage.Pump(tab2.Pending);
        StudioStage.Pump(tab2.Preview.Pending);
        Assert.True(tab2.Page.Parts![TextureSlots.Torso].IsAvailable);
    });

    [Fact]
    public void A_job_running_in_another_tab_makes_this_one_wait_with_a_reason() => StudioStage.OnSta(() =>
    {
        var other = new FakeJob(CleanupTabViewModel.CleanJobType) { Then = "gate" };
        var fixture = new StudioFixture(registry: new JobRegistry().Register(other).Register(new FakeJob(BodySwapJob.TypeName)));
        using var _f = fixture;
        var tab = fixture.Studio.BodySwap;
        fixture.PickBoth();
        var cleanup = fixture.Studio.Cleanup;
        fixture.Studio.SelectedTab = cleanup;
        cleanup.SelectTile("face");
        StudioStage.Pump(cleanup.Pending);
        fixture.Studio.SelectedTab = tab;
        _ = tab.Page;
        StudioStage.Pump(tab.Pending);
        Assert.Equal(StudioRunState.Ready, tab.Page.ActionBar.State);

        var run = cleanup.RunAsync();
        TabTestExtensions.PumpUntil(() => other.Wrote.IsSet);
        StudioStage.Pump();

        Assert.True(tab.Page.ActionBar.IsWaiting);
        Assert.Contains("another", tab.Page.ActionBar.DetailText, StringComparison.OrdinalIgnoreCase);
        Assert.False(tab.Page.ActionBar.CanPressPrimary);

        other.Release.Set();
        run.Finish();

        Assert.Equal(StudioRunState.Ready, tab.Page.ActionBar.State);
    });

    [Fact]
    public void The_plain_words_are_the_tabs_choices_both_ways() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        var page = (VarManager.App.TextureStudio.Tabs.BodySwapPage)tab.Page;

        Assert.Equal(["The body", "The face"], page.Directions.Select(d => d.Label));
        page.Directions[1].IsSelected = true;
        Assert.Equal(BodySwapTabViewModel.DirectionFace, tab.Direction);
        tab.SelectDirection(BodySwapTabViewModel.DirectionBody);
        Assert.True(page.Directions[0].IsSelected);
        Assert.False(page.Directions[1].IsSelected);
        // The tab's own names are as they were.
        Assert.Equal("Body to the face's tone", tab.Directions[0].Label);
    });

    [Fact]
    public void Every_setting_of_the_old_tab_is_on_the_page_and_its_binding_works() => StudioStage.OnSta(() =>
    {
        var (fixture, _, tab) = Arranged();
        using var _f = fixture;
        using var host = new TabHost(fixture);
        host.Layout(1600, 1000);
        foreach (var fold in StudioStage.Find<StudioFold>(host.Root))
            fold.IsExpanded = true;
        host.Layout(1600, 1000);

        string[] names = ["Tone match", "Neck seam", "Strength", "Face share", "Nipples and genitals", "Job file"];
        var elements = StudioStage.Find<System.Windows.FrameworkElement>(host.Root).ToList();
        foreach (var name in names)
            Assert.Contains(elements, e => System.Windows.Automation.AutomationProperties.GetName(e) == name || System.Windows.Automation.AutomationProperties.GetAutomationId(e) == name);
        foreach (var id in new[] { "BodySwapDirection", "BodySwapMode", "BodySwapMaterial", "RunJob", "DazFiles" })
            Assert.Contains(elements, e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == id);

        var strength = elements.OfType<Slider>().First(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Strength");
        strength.Value = 0.4;
        Assert.Equal(0.4, tab.Strength);
        var seam = elements.OfType<CheckBox>().First(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Neck seam");
        seam.IsChecked = false;
        Assert.False(tab.SeamOn);
        host.Layout(1600, 1000);
        // The neck setting hides with its switch.
        var share = elements.OfType<Slider>().First(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Face share");
        Assert.False(StudioStage.IsShown(share));
        var tone = elements.OfType<CheckBox>().First(s => System.Windows.Automation.AutomationProperties.GetName(s) == "Tone match");
        tone.IsChecked = false;
        host.Layout(1600, 1000);
        Assert.False(StudioStage.IsShown(strength));

        Assert.Empty(host.BindingErrors);
    });
}
