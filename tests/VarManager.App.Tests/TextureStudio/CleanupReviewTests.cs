using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-2a: the Cleanup tab shows what detection found before anything is cleaned. The first run finds the
/// spots (detect only), the tile and list show them, unticking (in the list or by a click on the tile)
/// puts the id in the job's <c>disable</c>, and the choices are kept per look and tile. A stand-in for
/// the clean job writes a fixed spot list, so these tests need no DAZ landmarks.
/// </summary>
public class CleanupReviewTests : IDisposable
{
    private static readonly TimeSpan Limit = TextureStudioRunTests.Limit;

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    /// <summary>
    /// Stands in for the clean job: a detect-only run writes three spots (diffuse, normal, both) and a
    /// hair region round the second; a clean run writes a "map" whose bytes say which spots it cleaned.
    /// </summary>
    internal sealed class FakeClean : IJobHandler
    {
        public string Type => CleanupTabViewModel.CleanJobType;

        public List<JobFile> Jobs { get; } = [];

        public void Run(JobContext context)
        {
            Jobs.Add(context.Job);
            var tile = context.Parameters.GetString("tile", null)!;
            string[] ids = [$"{tile}-d0001", $"{tile}-d0002", $"{tile}-n0001", $"{tile}-p0001"];
            if (context.Parameters.GetBool("detectOnly", false))
            {
                context.Output.Write($"{tile}_clean_candidates", ".json", Encoding.UTF8.GetBytes(SpotList(tile)));
                context.Output.Write($"{tile}_clean_overlay", ".png", StudioFixture.Grey(8, 0.5f));
                return;
            }
            var off = (context.Parameters.GetString("disable", null) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (off.FirstOrDefault(id => !ids.Contains(id)) is { } unknown)
                throw new JobException($"clean: \"{unknown}\" isn't a candidate of this run.");
            var cleaned = string.Join(",", ids.Where(id => !off.Contains(id)));
            context.Output.Write("diffuse_clean", ".png", Encoding.UTF8.GetBytes(cleaned));
        }

        public static string SpotList(string tile) => $$"""
            {
              "schemaVersion": 1, "tile": "{{tile}}", "resolution": 256, "detectOnly": true,
              "candidates": [
                { "id": "{{tile}}-d0001", "task": "blemish", "source": "diffuse", "channel": "L", "enabled": true, "score": 3.2,
                  "x": 40, "y": 50, "box": { "x": 36, "y": 46, "width": 9, "height": 9 }, "areaPx": 60, "radiusPx": 4 },
                { "id": "{{tile}}-d0002", "normal": [ "{{tile}}-n0007" ], "task": "blemish", "source": "both", "enabled": true, "score": 2.1,
                  "x": 120, "y": 130, "box": { "x": 117, "y": 127, "width": 7, "height": 7 }, "areaPx": 36, "radiusPx": 3 },
                { "id": "{{tile}}-n0001", "task": "blemish", "source": "normal", "channel": "normal", "relief": "raised", "enabled": true, "score": 1.5,
                  "x": 200, "y": 60, "box": { "x": 197, "y": 57, "width": 7, "height": 7 }, "areaPx": 30, "radiusPx": 3 },
                { "id": "{{tile}}-p0001", "task": "hair", "source": "diffuse", "enabled": true, "score": 0.6,
                  "x": 125, "y": 135, "box": { "x": 90, "y": 100, "width": 70, "height": 70 }, "areaPx": 3000, "radiusPx": 30 }
              ]
            }
            """;
    }

    private (StudioFixture Fixture, FakeClean Job, CleanupTabViewModel Tab) Arrange(string tile = "face")
    {
        var fake = new FakeClean();
        var fixture = new StudioFixture(registry: new JobRegistry().Register(fake));
        _fixtures.Add(fixture);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", tile);
        Assert.True(tab.CanBuild, tab.ProblemsText);
        return (fixture, fake, tab);
    }

    private static async Task<CleanupTabViewModel> FindSpots(CleanupTabViewModel tab)
    {
        await tab.RunAsync().WaitAsync(Limit);
        Assert.StartsWith("Done", tab.RunStatus);
        Assert.True(tab.IsReviewing, tab.ProblemsText);
        return tab;
    }

    private static JobFile Job(CleanupTabViewModel tab) => JobFile.Parse(tab.JobJson);

    private static string? Disable(CleanupTabViewModel tab) => Job(tab).Parameters["disable"]?.GetValue<string>();

    [Fact]
    public async Task The_first_run_only_finds_the_spots_and_the_next_one_cleans()
    {
        var (_, fake, tab) = Arrange();

        // Nothing found yet: the job only looks (detect only), and says so on the button.
        Assert.False(tab.IsReviewing);
        Assert.Equal("Find spots", tab.RunLabel);
        var detect = Job(tab);
        Assert.Equal("clean", detect.Type);
        Assert.True(detect.Parameters["detectOnly"]!.GetValue<bool>());
        Assert.Equal("face", detect.Parameters["tile"]!.GetValue<string>());
        // Every map of the tile goes in together (texture rule 6): the look has face normal, specular and gloss.
        Assert.Equal("diffuse,normal,specular,gloss", detect.Parameters["roles"]!.GetValue<string>());
        Assert.Equal(6, detect.Inputs.Count);
        Assert.Empty(tab.Candidates);
        Assert.IsAssignableFrom<ImageSource>(tab.TileImage);

        await FindSpots(tab);

        Assert.Single(fake.Jobs);
        Assert.Equal("Clean", tab.RunLabel);
        Assert.Equal(256, tab.Resolution);
        Assert.Equal(["face-d0001", "face-d0002", "face-n0001", "face-p0001"], tab.Candidates.Select(c => c.Id));
        Assert.Equal([CandidateKinds.Diffuse, CandidateKinds.Both, CandidateKinds.Normal, CandidateKinds.Hair], tab.Candidates.Select(c => c.Kind));
        Assert.All(tab.Candidates, c => Assert.True(c.IsEnabled));
        var clean = Job(tab);
        Assert.False(clean.Parameters.ContainsKey("detectOnly"));
        Assert.False(clean.Parameters.ContainsKey("disable"));
        Assert.Equal(detect.Inputs, clean.Inputs);
        Assert.StartsWith("4 spots found: all will be cleaned", tab.SummaryText);

        await tab.RunAsync().WaitAsync(Limit);
        Assert.StartsWith("Done", tab.RunStatus);
        Assert.Equal(2, fake.Jobs.Count);
        Assert.False(fake.Jobs[1].Parameters.ContainsKey("detectOnly"));
    }

    [Fact]
    public async Task Unticking_a_spot_in_the_list_leaves_it_out_of_the_clean()
    {
        var (_, fake, tab) = Arrange();
        await FindSpots(tab);

        tab.Candidates[1].IsEnabled = false;
        tab.Candidates[3].IsEnabled = false;

        Assert.Equal("face-d0002,face-p0001", Disable(tab));
        Assert.StartsWith("4 spots found: 2 will be cleaned, 2 stay as they are", tab.SummaryText);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.Equal("face-d0002,face-p0001", fake.Jobs[^1].Parameters["disable"]!.GetValue<string>());
        Assert.Equal("face-d0001,face-n0001", File.ReadAllText(tab.RunOutputs.Single(o => o.Name.StartsWith("diffuse_clean_", StringComparison.Ordinal)).Path));

        tab.Candidates[1].IsEnabled = true;
        Assert.Equal("face-p0001", Disable(tab));
    }

    [Fact]
    public async Task Clicking_a_spot_on_the_tile_toggles_it_and_the_list_follows()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);
        var spot = tab.Candidates[0];

        // A click on the spot's centre texel (continuous coordinates: texel 40 covers 40 to 41).
        Assert.Same(spot, tab.ToggleAt(40.5, 50.5));
        Assert.False(spot.IsEnabled);
        Assert.Same(spot, tab.SelectedCandidate);
        Assert.Equal("face-d0001", Disable(tab));

        // Again: ticked again.
        Assert.Same(spot, tab.ToggleAt(42, 52));
        Assert.True(spot.IsEnabled);
        Assert.Null(Disable(tab));

        // The small spot inside the hair region is picked before the region; outside it, the region.
        Assert.Same(tab.Candidates[1], tab.ToggleAt(120.5, 130.5));
        Assert.Same(tab.Candidates[3], tab.ToggleAt(100, 160));
        Assert.Equal("face-d0002,face-p0001", Disable(tab));

        // Nowhere near a spot: nothing changes.
        Assert.Null(tab.ToggleAt(5, 250));
        Assert.Equal("face-d0002,face-p0001", Disable(tab));
    }

    [Fact]
    public async Task Choices_reload_with_the_look_after_a_restart_and_give_the_same_job()
    {
        var (fixture, fake, tab) = Arrange();
        await FindSpots(tab);
        tab.Candidates[2].IsEnabled = false;
        var job = tab.JobJson;
        Assert.True(File.Exists(fixture.Paths.ChoicesFile));

        // A new start of the app over the same data folder.
        var again = await Restart(fixture, fake, "face");

        // The spots of this job were found before: they show at once, with the choice made then.
        Assert.True(again.IsReviewing);
        Assert.Equal([true, true, false, true], again.Candidates.Select(c => c.IsEnabled));
        Assert.Equal(job, again.JobJson);
    }

    /// <summary>A new start of the app over the fixture's data folder: Hana picked, Cleanup on <paramref name="tile"/>.</summary>
    private static async Task<CleanupTabViewModel> Restart(StudioFixture fixture, FakeClean fake, string tile)
    {
        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), fixture.Paths,
            work: StudioWork.Inline, registry: new JobRegistry().Register(fake));
        studio.SetDazScan(fixture.Daz);
        await studio.ReloadAsync().WaitAsync(Limit);
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;
        studio.Cleanup.SelectTile(tile);
        await studio.Cleanup.Pending.WaitAsync(Limit);
        return studio.Cleanup;
    }

    [Fact]
    public async Task Choices_are_kept_per_look_and_tile()
    {
        var (fixture, _, tab) = Arrange();
        await FindSpots(tab);
        tab.Candidates[0].IsEnabled = false;

        // The torso is another job: its spots are found on their own, and nothing is unticked there.
        tab.SelectTile("torso");
        Assert.False(tab.IsReviewing);
        Assert.Empty(tab.Candidates);
        await FindSpots(tab);
        Assert.All(tab.Candidates, c => Assert.True(c.IsEnabled));
        Assert.Null(Disable(tab));

        // Another look: nothing found for it yet.
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        Assert.False(tab.IsReviewing);

        // Back to Hana's face: the choice is still there.
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        tab.SelectTile("face");
        Assert.True(tab.IsReviewing);
        Assert.False(tab.Candidates[0].IsEnabled);
        Assert.Equal("face-d0001", Disable(tab));

        var store = new CleanupChoicesStore(fixture.Paths.ChoicesFile);
        store.Load();
        var look = fixture.Studio.Look!.Key;
        Assert.Equal(["face-d0001"], store.Disabled(look, "face"));
        Assert.Empty(store.Disabled(look, "torso"));
    }

    [Fact]
    public async Task A_re_run_from_the_history_keeps_the_choices_and_gives_the_same_output()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);
        tab.Candidates[0].IsEnabled = false;
        await tab.RunAsync().WaitAsync(Limit);
        var first = tab.History[0];
        var bytes = tab.RunOutputs.Select(o => File.ReadAllBytes(o.Path)).ToList();

        // The user changes their mind afterwards; the history's job is the one that ran.
        tab.Candidates[0].IsEnabled = true;
        await tab.RerunAsync(first).WaitAsync(Limit);

        Assert.Equal(first.Run.Job, tab.History[0].Run.Job);
        Assert.Contains("\"disable\": \"face-d0001\"", tab.History[0].Run.Job);
        Assert.Equal(first.Run.Outputs, tab.History[0].Run.Outputs);
        Assert.Equal(bytes, tab.History[0].Run.Outputs.Select(File.ReadAllBytes).ToList());
    }

    [Fact]
    public async Task Unticking_everything_leaves_nothing_to_clean()
    {
        var (_, _, tab) = Arrange();
        await FindSpots(tab);

        tab.UntickAllCommand.Execute(null);

        Assert.All(tab.Candidates, c => Assert.False(c.IsEnabled));
        Assert.False(tab.CanBuild);
        Assert.Contains("nothing to clean", tab.ProblemsText);

        tab.TickAllCommand.Execute(null);
        Assert.True(tab.CanBuild, tab.ProblemsText);
        Assert.Null(Disable(tab));
    }

    [Fact]
    public async Task A_stored_choice_for_a_spot_not_found_now_is_kept_but_not_sent()
    {
        var (fixture, fake, _) = Arrange();
        var look = fixture.Studio.Look!.Key;
        var store = new CleanupChoicesStore(fixture.Paths.ChoicesFile);
        store.SetDisabled(look, "torso", ["torso-d0002", "torso-d0099"]);

        var tab = await FindSpots(await Restart(fixture, fake, "torso"));

        // The job never names an id this run didn't find (the clean job refuses those).
        Assert.Equal("torso-d0002", Disable(tab));
        Assert.Contains("torso-d0099", tab.ChoicesNotice);
        Assert.False(tab.Candidates[1].IsEnabled);

        // A later change keeps the unmatched choice in the file.
        tab.Candidates[0].IsEnabled = false;
        store.Load();
        Assert.Equal(["torso-d0001", "torso-d0002", "torso-d0099"], store.Disabled(look, "torso"));
    }

    [Fact]
    public void The_spot_list_reads_the_clean_jobs_format()
    {
        var list = CleanupCandidateList.Parse("x.json", FakeClean.SpotList("torso"));

        Assert.Equal("torso", list.Tile);
        Assert.Equal(256, list.Resolution);
        var both = list.Candidates[1];
        Assert.Equal(("torso-d0002", "blemish", "both"), (both.Id, both.Task, both.Source));
        Assert.Equal((117, 127, 7, 7), both.Box);
        Assert.Equal("raised", list.Candidates[2].Relief);
        Assert.Equal(CandidateKinds.Hair, list.Candidates[3].Kind);
        Assert.Equal(3000, list.Candidates[3].Area);
    }

    [Fact]
    public void A_damaged_spot_list_is_an_error_naming_the_file()
    {
        using var temp = new VarManager.Fixtures.TempDirectory();
        var path = temp.Combine("face_clean_candidates_00.json");
        File.WriteAllText(path, "{ \"resolution\": ");

        var e = Assert.Throws<InvalidDataException>(() => CleanupCandidateList.Load(path));
        Assert.Contains(path, e.Message);
    }

    [Fact]
    public void Zoom_stays_between_fit_and_32_times()
    {
        var (_, _, tab) = Arrange();
        Assert.Equal(1, tab.Zoom);
        Assert.False(tab.ZoomOutCommand.CanExecute(null));
        for (var i = 0; i < 8; i++)
            tab.ZoomInCommand.Execute(null);
        Assert.Equal(CleanupTabViewModel.MaxZoom, tab.Zoom);
        Assert.False(tab.ZoomInCommand.CanExecute(null));
        tab.ZoomFitCommand.Execute(null);
        Assert.Equal("100%", tab.ZoomText);
    }
}
