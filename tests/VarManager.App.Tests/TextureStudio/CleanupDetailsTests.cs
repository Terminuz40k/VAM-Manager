using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T7-7: the Cleanup tab's details pane (every change the next clean makes, grouped by kind, each with
/// show/hide, on/off, remove and a click that centres the tile), Reset (with a confirmation, undoable
/// until the next run, never deleting a mask file) and the sensitivity setting (in the job, kept per
/// look and tile). A stand-in for the clean job (<see cref="CleanupReviewTests.FakeClean"/>) writes a
/// fixed spot list: two diffuse-or-both spots, one normal-map bump and one hair region.
/// </summary>
public class CleanupDetailsTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private (StudioFixture Fixture, CleanupReviewTests.FakeClean Job, CleanupTabViewModel Tab) Arrange()
    {
        var fake = new CleanupReviewTests.FakeClean();
        var fixture = new StudioFixture(registry: new JobRegistry().Register(fake));
        _fixtures.Add(fixture);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild, tab.ProblemsText);
        return (fixture, fake, tab);
    }

    private static async Task FindSpots(CleanupTabViewModel tab)
    {
        await tab.RunAsync().WaitAsync(Limit);
        Assert.True(tab.IsReviewing, tab.ProblemsText);
    }

    private static JobFile Job(CleanupTabViewModel tab) => JobFile.Parse(tab.JobJson);

    private static string? Disable(CleanupTabViewModel tab) => Job(tab).Parameters["disable"]?.GetValue<string>();

    private static string Roles(CleanupTabViewModel tab) => Job(tab).Parameters["roles"]!.GetValue<string>();

    private static CleanupChangeGroup Group(CleanupTabViewModel tab, string key) => tab.Details.Groups.Single(g => g.Key == key);

    [Fact]
    public void The_section_shows_the_cleanup_changes_in_the_detail_pane_on_the_cleanup_tab_only()
    {
        var (fixture, _, tab) = Arrange();
        var studio = fixture.Studio;
        Assert.Same(studio.Cleanup, studio.SelectedTab);
        // T9-8: the pane shows the tab's guide, with the changes below it on Cleanup only.
        Assert.Same(tab.Details, studio.StudioDetail.Extra);
        Assert.True(studio.HasDetail);
        studio.SelectedTab = studio.Brows;
        Assert.Null(studio.StudioDetail.Extra);
        studio.SelectedTab = studio.Cleanup;
        Assert.Same(tab.Details, studio.StudioDetail.Extra);
    }

    [Fact]
    public async Task The_details_list_the_spots_by_kind_with_counts_and_switching_one_off_there_matches_the_tile_and_the_job()
    {
        var (_, _, tab) = Arrange();
        Assert.False(tab.Details.HasChanges);
        Assert.StartsWith("Nothing yet", tab.Details.Summary);
        await FindSpots(tab);

        // Grouped by what found them, in the tab's order: diffuse, normal map, both, hair.
        Assert.Equal([CandidateKinds.Diffuse, CandidateKinds.Normal, CandidateKinds.Both, CandidateKinds.Hair], tab.Details.Groups.Select(g => g.Key));
        Assert.All(tab.Details.Groups, g => Assert.Equal("1", g.CountText));
        // The entries are the tab's own spots: the same objects the tile draws and the list ticks.
        var both = (CleanupCandidate)Group(tab, CandidateKinds.Both).Items.Single();
        Assert.Same(tab.Candidates.Single(c => c.Id == "face-d0002"), both);
        Assert.StartsWith("The next clean changes 4 spots", tab.Details.Summary);

        // Off in the details pane: unticked in the tab's list, grey on the tile, in the job's disable.
        both.IsEnabled = false;
        Assert.False(tab.Candidates[1].IsEnabled);
        Assert.Equal("face-d0002", Disable(tab));
        Assert.Equal("1, 0 on", Group(tab, CandidateKinds.Both).CountText);
        Assert.StartsWith("The next clean changes 3 spots", tab.Details.Summary);
        Assert.StartsWith("4 spots found: 3 will be cleaned, 1 stays", tab.SummaryText);

        // Hidden on the tile only: still cleaned, so not in the job's disable.
        var normal = tab.Candidates.Single(c => c.Kind == CandidateKinds.Normal);
        normal.IsShown = false;
        Assert.Equal("face-d0002", Disable(tab));
        // A click on the tile where a hidden spot is doesn't hit it.
        Assert.Null(tab.ToggleAt(normal.X + 0.5, normal.Y + 0.5));

        // On again in the tab's list: on in the details pane too.
        tab.Candidates[1].IsEnabled = true;
        Assert.True(both.IsEnabled);
        Assert.Equal("1", Group(tab, CandidateKinds.Both).CountText);
        Assert.Null(Disable(tab));
    }

    [Fact]
    public async Task Removing_a_spot_in_the_details_leaves_it_as_it_is_stays_removed_after_a_restart_and_ticking_it_again_brings_it_back()
    {
        var (fixture, fake, tab) = Arrange();
        await FindSpots(tab);
        var spot = tab.Candidates[0];

        tab.Details.RemoveCommand.Execute(spot);

        Assert.False(spot.IsEnabled);
        Assert.False(spot.IsShown);
        Assert.True(spot.IsRemoved);
        Assert.DoesNotContain(tab.Details.Groups, g => g.Key == CandidateKinds.Diffuse);
        Assert.Equal("face-d0001", Disable(tab));
        // Stored as removed: after a new start it is still off and still out of the details.
        Assert.True(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Spots(fixture.Studio.Look!.Key, "face").Single().Removed);
        var again = await Restart(fixture, fake);
        var back = again.Candidates.Single(c => c.Id == "face-d0001");
        Assert.True(back.IsRemoved);
        Assert.False(back.IsEnabled);
        Assert.False(back.IsShown);
        Assert.DoesNotContain(again.Details.Groups, g => g.Key == CandidateKinds.Diffuse);
        Assert.Equal("face-d0001", Disable(again));
        // Removing a spot already unticked stores it as removed too.
        var other = again.Candidates.Single(c => c.Id == "face-n0001");
        other.IsEnabled = false;
        again.Details.RemoveCommand.Execute(other);
        Assert.Equal(2, new CleanupChoicesStore(fixture.Paths.ChoicesFile).Spots(fixture.Studio.Look!.Key, "face").Count(s => s.Removed == true));
        // Still in the tab's list, unticked: ticking it there makes it a change again.
        Assert.Contains(spot, tab.Candidates);
        spot.IsEnabled = true;
        Assert.True(spot.IsShown);
        Assert.False(spot.IsRemoved);
        Assert.Contains(tab.Details.Groups, g => g.Key == CandidateKinds.Diffuse);
        Assert.Null(Disable(tab));
    }

    [Fact]
    public async Task A_click_in_the_details_centres_the_tile_on_the_spot_or_the_mask()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);
        var spot = tab.Candidates.Single(c => c.Id == "face-n0001");

        tab.Details.FocusCommand.Execute(spot);

        Assert.Same(spot, tab.SelectedCandidate);
        Assert.Equal(spot.X + 0.5, tab.Focus!.X);
        Assert.Equal(spot.Y + 0.5, tab.Focus.Y);
        Assert.True(tab.Zoom > 1);

        // The same entry again (after panning away): a new focus, so the tile centres on it again.
        var first = tab.Focus;
        var raised = 0;
        tab.PropertyChanged += (_, e) => raised += e.PropertyName == nameof(CleanupTabViewModel.Focus) ? 1 : 0;
        tab.Details.FocusCommand.Execute(spot);
        Assert.NotSame(first, tab.Focus);
        Assert.Equal(1, raised);
        Assert.Equal(first.X, tab.Focus!.X);

        // A hair region: its box's middle.
        var hair = tab.Candidates.Single(c => c.Kind == CandidateKinds.Hair);
        tab.Details.FocusCommand.Execute(hair);
        Assert.Equal(hair.Box.X + hair.Box.Width / 2.0, tab.Focus!.X);

        // A painted mask: the middle of what it covers.
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.BrushSize = 8;
        tab.Paint((200, 60));
        await tab.Pending.WaitAsync(Limit);
        var focus = tab.Focus;
        tab.Details.FocusCommand.Execute(tab.Layer(MaskRoles.Protect));
        Assert.NotSame(focus, tab.Focus);
        Assert.InRange(tab.Focus!.X, 196, 204);
        Assert.InRange(tab.Focus.Y, 56, 64);
    }

    [Fact]
    public async Task Painted_masks_are_listed_and_a_mask_switched_off_leaves_the_job_and_stays_off_after_a_restart()
    {
        var (fixture, fake, tab) = Arrange();
        await FindSpots(tab);
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 10;
        tab.Paint((60, 60), (90, 60));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.Paint((200, 200));
        await tab.Pending.WaitAsync(Limit);

        var masks = Group(tab, CleanupDetailsViewModel.MasksKey);
        Assert.Equal([tab.Layer(MaskRoles.Fix), tab.Layer(MaskRoles.Protect)], masks.Items);
        Assert.Equal("2", masks.CountText);
        Assert.Equal("Painted", tab.Layer(MaskRoles.Fix).DetailText);
        Assert.Contains("fix", Roles(tab));

        // Off: kept and stored, but the clean job doesn't get it.
        tab.Layer(MaskRoles.Fix).IsOn = false;
        await tab.Pending.WaitAsync(Limit);
        Assert.DoesNotContain("fix", Roles(tab));
        Assert.Contains("protect", Roles(tab));
        Assert.True(tab.Layer(MaskRoles.Fix).HasPaint);
        Assert.Equal("2, 1 on", Group(tab, CleanupDetailsViewModel.MasksKey).CountText);
        Assert.EndsWith("off, not in the clean", tab.Layer(MaskRoles.Fix).DetailText);
        var stored = new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(fixture.Studio.Look!.Key, "face");
        Assert.True(stored.Single(m => m.Role == MaskRoles.Fix).Off);
        Assert.Null(stored.Single(m => m.Role == MaskRoles.Protect).Off);

        // A new start: still off.
        var again = await Restart(fixture, fake);
        Assert.False(again.Layer(MaskRoles.Fix).IsOn);
        Assert.True(again.Layer(MaskRoles.Fix).HasPaint);
        Assert.DoesNotContain("fix", Roles(again));

        // Remove: the painting is rubbed out (Undo puts it back); the file stays on disk.
        var file = Directory.GetFiles(fixture.Paths.CleanupMasksFolder, "protect_*.png").Single();
        again.Details.RemoveCommand.Execute(again.Layer(MaskRoles.Protect));
        await again.Pending.WaitAsync(Limit);
        Assert.False(again.Layer(MaskRoles.Protect).HasPaint);
        Assert.DoesNotContain("protect", Roles(again));
        Assert.True(File.Exists(file));
        again.UndoCommand.Execute(null);
        await again.Pending.WaitAsync(Limit);
        Assert.True(again.Layer(MaskRoles.Protect).HasPaint);
        Assert.Contains("protect", Roles(again));
    }

    [Fact]
    public async Task Reset_asks_then_clears_the_spots_choices_and_masks_and_undo_reset_puts_them_back_until_the_next_run()
    {
        var (fixture, fake, tab) = Arrange();
        await FindSpots(tab);
        tab.Candidates[0].IsEnabled = false;
        tab.Candidates[3].IsEnabled = false;
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 10;
        tab.Paint((60, 60), (90, 60));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.Paint((200, 200));
        tab.Layer(MaskRoles.Protect).IsOn = false;
        await tab.Pending.WaitAsync(Limit);
        var maskFiles = Directory.GetFiles(fixture.Paths.CleanupMasksFolder);
        Assert.NotEmpty(maskFiles);
        var before = Job(tab).ToJson();
        var fixValues = (byte[])tab.Layer(MaskRoles.Fix).Mask!.Values.Clone();
        var look = fixture.Studio.Look!.Key;

        // No: nothing changes.
        var asked = new List<string>();
        tab.Confirm = q =>
        {
            asked.Add(q);
            return false;
        };
        Assert.True(tab.ResetCommand.CanExecute(null));
        tab.ResetCommand.Execute(null);
        Assert.Single(asked);
        Assert.True(tab.IsReviewing);
        Assert.Equal(before, Job(tab).ToJson());

        // Yes: the spots found leave the screen (Find spots again), the choices and masks are cleared.
        tab.Confirm = _ => true;
        tab.ResetCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.False(tab.IsReviewing);
        Assert.Equal("Find spots", tab.RunLabel);
        Assert.Empty(tab.Candidates);
        Assert.All(tab.Layers, l => Assert.False(l.HasPaint || l.HasRegion));
        Assert.False(tab.Details.HasChanges);
        Assert.True(tab.HasResetNotice);
        var store = new CleanupChoicesStore(fixture.Paths.ChoicesFile);
        Assert.Empty(store.Spots(look, "face"));
        Assert.Empty(store.Masks(look, "face"));
        // The mask files are never deleted: a job in the history still reads them.
        Assert.All(maskFiles, f => Assert.True(File.Exists(f)));
        Assert.False(tab.CanUndo);

        // Undo reset: everything back, the list on screen again with the same ticks.
        Assert.True(tab.UndoResetCommand.CanExecute(null));
        tab.UndoResetCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.True(tab.IsReviewing);
        Assert.False(tab.Candidates[0].IsEnabled);
        Assert.False(tab.Candidates[3].IsEnabled);
        Assert.Equal(fixValues, tab.Layer(MaskRoles.Fix).Mask!.Values);
        Assert.True(tab.Layer(MaskRoles.Protect).HasPaint);
        Assert.False(tab.Layer(MaskRoles.Protect).IsOn);
        Assert.Equal(before, Job(tab).ToJson());
        Assert.False(tab.HasResetNotice);
        store = new CleanupChoicesStore(fixture.Paths.ChoicesFile);
        Assert.Equal(2, store.Spots(look, "face").Count);
        Assert.Equal([MaskRoles.Fix, MaskRoles.Protect], store.Masks(look, "face").Select(m => m.Role));
        Assert.True(store.Masks(look, "face")[1].Off);

        // Reset again, then a run: Undo reset is gone, and the spots found by the run are all ticked.
        tab.ResetCommand.Execute(null);
        await tab.Pending.WaitAsync(Limit);
        Assert.Equal("Find spots", tab.RunLabel);
        await tab.RunAsync().WaitAsync(Limit);
        await tab.Pending.WaitAsync(Limit);
        Assert.True(tab.IsReviewing);
        Assert.All(tab.Candidates, c => Assert.True(c.IsEnabled));
        Assert.False(tab.UndoResetCommand.CanExecute(null));
        Assert.False(tab.HasResetNotice);
        Assert.Equal(2, fake.Jobs.Count);
    }

    /// <summary>Holds the studio's background work until <see cref="Open"/> (a refresh in flight).</summary>
    private sealed class GatedWork : StudioWork
    {
        private TaskCompletionSource _gate = Completed();

        private static TaskCompletionSource Completed()
        {
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done.SetResult();
            return done;
        }

        public void Close() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Open() => _gate.TrySetResult();

        public override async Task<T> Run<T>(Func<T> work)
        {
            await _gate.Task;
            return work();
        }
    }

    [Fact]
    public async Task Reset_before_the_stored_masks_have_loaded_clears_them_and_undo_reset_reads_them_again()
    {
        var (fixture, fake, tab) = Arrange();
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 10;
        tab.Paint((60, 60), (90, 60));
        await tab.Pending.WaitAsync(Limit);
        var fixValues = (byte[])tab.Layer(MaskRoles.Fix).Mask!.Values.Clone();
        var look = fixture.Studio.Look!.Key;
        Assert.Single(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(look, "face"));

        // A new start whose first refresh (the one that reads the stored paintings) hasn't finished.
        var work = new GatedWork();
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: work, registry: new JobRegistry().Register(fake));
        studio.SetDazScan(fixture.Daz);
        await studio.ReloadAsync().WaitAsync(Limit);
        work.Close();
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;
        studio.Cleanup.SelectTile("face");
        var again = studio.Cleanup;
        Assert.Null(again.Layer(MaskRoles.Fix).Mask);

        Assert.True(again.ResetCommand.CanExecute(null));
        again.ResetCommand.Execute(null);
        Assert.Empty(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(look, "face"));
        work.Open();
        await again.Pending.WaitAsync(Limit);
        await again.Pending.WaitAsync(Limit);
        // The refresh in flight doesn't bring the painting back, on the tile or in the store.
        Assert.False(again.Layer(MaskRoles.Fix).HasPaint);
        Assert.Empty(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(look, "face"));

        // Undo reset: stored again and read back.
        again.UndoResetCommand.Execute(null);
        Assert.Single(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(look, "face"));
        await again.Pending.WaitAsync(Limit);
        Assert.Equal(fixValues, again.Layer(MaskRoles.Fix).Mask!.Values);
        Assert.Single(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Masks(look, "face"));
    }

    [Fact]
    public async Task The_sensitivity_goes_into_the_job_and_is_kept_per_look_and_tile()
    {
        var (fixture, fake, tab) = Arrange();
        // The tab writes the parameter explicitly, the calm default unless changed.
        Assert.Equal(SpotStrength.DefaultSensitivity, Job(tab).Parameters["sensitivity"]!.GetValue<double>(), 6);
        Assert.Equal(SpotStrength.DefaultSensitivity, tab.Sensitivity, 6);
        await FindSpots(tab);

        tab.Sensitivity = 0.74;
        await tab.Pending.WaitAsync(Limit);
        Assert.Equal(0.7, tab.Sensitivity, 6);
        Assert.Equal(0.7, Job(tab).Parameters["sensitivity"]!.GetValue<double>(), 6);
        // Another value is another detection: the spots are found again before anything is cleaned.
        Assert.False(tab.IsReviewing);
        Assert.Equal("Find spots", tab.RunLabel);
        Assert.Equal(0.7, new CleanupChoicesStore(fixture.Paths.ChoicesFile).Sensitivity(fixture.Studio.Look!.Key, "face")!.Value, 6);

        // Another tile has its own; back on this one it is as left; a restart keeps it.
        tab.SelectTile("torso");
        await tab.Pending.WaitAsync(Limit);
        Assert.Equal(SpotStrength.DefaultSensitivity, tab.Sensitivity, 6);
        tab.SelectTile("face");
        await tab.Pending.WaitAsync(Limit);
        Assert.Equal(0.7, tab.Sensitivity, 6);
        var again = await Restart(fixture, fake);
        Assert.Equal(0.7, again.Sensitivity, 6);

        // Back to the default: the list found at the default is shown again, and nothing is stored.
        again.Sensitivity = SpotStrength.DefaultSensitivity;
        await again.Pending.WaitAsync(Limit);
        Assert.True(again.IsReviewing);
        Assert.Null(new CleanupChoicesStore(fixture.Paths.ChoicesFile).Sensitivity(fixture.Studio.Look!.Key, "face"));
    }

    [Fact]
    public async Task Many_spots_unticked_earlier_are_named_briefly()
    {
        var (fixture, _, tab) = Arrange();
        var look = fixture.Studio.Look!.Key;
        new CleanupChoicesStore(fixture.Paths.ChoicesFile).SetSpots(look, "face",
            Enumerable.Range(0, 40).Select(k => new CleanupSpot { Id = $"face-d{k + 100:D4}", X = 5 + k * 6, Y = 240, Radius = 2, Resolution = 256 }));
        var again = await Restart(fixture, new CleanupReviewTests.FakeClean());
        await again.RunAsync().WaitAsync(Limit);
        await again.Pending.WaitAsync(Limit);
        var notice = again.ChoicesNotice!;
        Assert.StartsWith("40 spots you unticked earlier aren't in this list", notice);
        Assert.Contains("and 37 more", notice);
        Assert.True(notice.Length < 400, notice);
    }

    private static async Task<CleanupTabViewModel> Restart(StudioFixture fixture, CleanupReviewTests.FakeClean fake)
    {
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: StudioWork.Inline, registry: new JobRegistry().Register(fake));
        studio.SetDazScan(fixture.Daz);
        await studio.ReloadAsync().WaitAsync(Limit);
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;
        studio.Cleanup.SelectTile("face");
        await studio.Cleanup.Pending.WaitAsync(Limit);
        return studio.Cleanup;
    }
}
