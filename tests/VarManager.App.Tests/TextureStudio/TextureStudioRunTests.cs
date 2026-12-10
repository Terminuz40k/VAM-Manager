using System.Text;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-4 acceptance: running a tab's job from the screen with progress and cancel (cancel leaves no
/// partial outputs), and a history per look that lists the runs and re-runs them.
/// </summary>
public class TextureStudioRunTests : IDisposable
{
    /// <summary>The longest any await in these tests may take, so a run that never ends fails instead of hanging.</summary>
    internal static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private StudioFixture Fixture(JobRegistry? registry = null, int lookVersion = 1)
    {
        var fixture = new StudioFixture(registry: registry, lookVersion: lookVersion);
        _fixtures.Add(fixture);
        return fixture;
    }

    /// <summary>
    /// Stands in for a job type (registered under the real type's name, so the tab's job runs it):
    /// writes a file, then waits to be cancelled, fails, or finishes, as the test says.
    /// </summary>
    private sealed class FakeJob(string type) : IJobHandler
    {
        public string Type => type;

        public ManualResetEventSlim Wrote { get; } = new();

        public string Then { get; set; } = "finish";

        /// <summary>With Then "gate": the run finishes once this is set.</summary>
        public ManualResetEventSlim Release { get; } = new();

        public void Run(JobContext context)
        {
            context.Report("First step", 0.5);
            context.Output.Write("partial", ".png", Encoding.UTF8.GetBytes("not a real png"));
            Wrote.Set();
            switch (Then)
            {
                case "wait":
                    // Polls like a long job between its steps, until Cancel.
                    for (var i = 0; i < 3000; i++)
                    {
                        context.Report("Working");
                        Thread.Sleep(10);
                    }
                    throw new InvalidOperationException("the test was never cancelled");
                case "gate":
                    Release.Wait(TimeSpan.FromSeconds(30));
                    break;
                case "fail":
                    throw new JobException($"{type}: the second tile is damaged");
                case "crash":
                    throw new IndexOutOfRangeException("a bug");
            }
            context.Output.Write("face_clean_overlay", ".png", Encoding.UTF8.GetBytes("sheet"));
        }
    }

    private static (StudioFixture Fixture, FakeJob Job, CleanupTabViewModel Tab) WithFake(TextureStudioRunTests test, string then, int lookVersion = 1)
    {
        var fake = new FakeJob(CleanupTabViewModel.CleanJobType) { Then = then };
        var fixture = test.Fixture(new JobRegistry().Register(fake), lookVersion);
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(fixture, "cleanup", "face");
        Assert.True(tab.CanBuild);
        return (fixture, fake, tab);
    }

    private static List<string> FilesUnder(string folder) =>
        Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories).ToList() : [];

    [Fact]
    public async Task Run_writes_the_outputs_lists_them_and_shows_the_review_sheet()
    {
        var (fixture, _, tab) = WithFake(this, "finish");
        var output = tab.OutputFolder!;

        Assert.True(tab.RunCommand.CanExecute(null));
        await tab.RunAsync().WaitAsync(Limit);

        Assert.False(tab.IsRunning);
        Assert.StartsWith("Done in ", tab.RunStatus);
        Assert.False(tab.RunFailed);
        Assert.Collection(tab.RunOutputs,
            o => Assert.StartsWith("partial_", o.Name),
            o => Assert.StartsWith("face_clean_overlay_", o.Name),
            o => Assert.StartsWith("job_", o.Name));
        Assert.All(tab.RunOutputs, o => Assert.StartsWith(fixture.Paths.Roots.Staging, o.Path, StringComparison.OrdinalIgnoreCase));
        Assert.All(tab.RunOutputs, o => Assert.StartsWith(output, o.Path, StringComparison.OrdinalIgnoreCase));
        Assert.True(tab.HasReviewSheet);
        Assert.Contains("face_clean_overlay_", tab.ReviewSheetPath);
        Assert.True(tab.OpenFolderCommand.CanExecute(null));
        string? opened = null;
        fixture.Studio.Runs.OpenFolder = f => opened = f;
        tab.OpenFolderCommand.Execute(null);
        Assert.Equal(output, opened);
    }

    [Fact]
    public async Task Progress_shows_the_step_while_running_and_other_tabs_wait()
    {
        var (fixture, fake, tab) = WithFake(this, "wait");

        var running = tab.RunAsync();
        Assert.True(fake.Wrote.Wait(TimeSpan.FromSeconds(30)));
        Assert.True(SpinWait.SpinUntil(() => tab.RunStatus?.Contains("Working") == true, TimeSpan.FromSeconds(10)));

        Assert.True(tab.IsRunning);
        Assert.StartsWith("Running clean: ", tab.RunStatus);
        Assert.False(tab.RunCommand.CanExecute(null));
        Assert.False(fixture.Studio.Brows.CanRunNow);
        Assert.True(tab.CancelCommand.CanExecute(null));

        tab.CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(fixture.Studio.Brows.CanRunNow);
        Assert.True(tab.RunCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cancel_leaves_no_partial_outputs_and_is_recorded()
    {
        var (fixture, fake, tab) = WithFake(this, "wait");
        var output = tab.OutputFolder!;

        var running = tab.RunAsync();
        Assert.True(fake.Wrote.Wait(TimeSpan.FromSeconds(30)));
        Assert.Single(FilesUnder(output)); // the partial file is there while it runs
        tab.CancelCommand.Execute(null);
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(tab.IsRunning);
        Assert.StartsWith("Cancelled.", tab.RunStatus);
        Assert.False(Directory.Exists(output));
        Assert.Empty(FilesUnder(fixture.Paths.StudioFolder));
        Assert.Empty(tab.RunOutputs);
        var item = Assert.Single(tab.History);
        Assert.Equal(StudioRunResults.Cancelled, item.Run.Result);
        Assert.Empty(item.Run.Outputs);
        Assert.False(item.OpenOutputsCommand.CanExecute(null));
    }

    [Theory]
    [InlineData("fail", "the second tile is damaged")]
    [InlineData("crash", "IndexOutOfRangeException: a bug")]
    public async Task A_failed_run_keeps_nothing_and_says_why(string then, string message)
    {
        var (fixture, _, tab) = WithFake(this, then);

        await tab.RunAsync().WaitAsync(Limit);

        Assert.True(tab.RunFailed);
        Assert.StartsWith("Failed: ", tab.RunStatus);
        Assert.Contains(message, tab.RunStatus);
        Assert.Empty(FilesUnder(fixture.Paths.StudioFolder));
        var item = Assert.Single(tab.History);
        Assert.Equal(StudioRunResults.Failed, item.Run.Result);
        Assert.Contains(message, item.Run.Message);
        Assert.True(item.IsFailed);
        Assert.StartsWith("Failed: ", item.ResultText);
    }

    [Fact]
    public async Task History_lists_the_runs_of_the_look_newest_first_and_survives_a_restart()
    {
        var (fixture, _, tab) = WithFake(this, "finish");
        await tab.RunAsync().WaitAsync(Limit);
        tab.SelectTile("torso");
        await tab.RunAsync().WaitAsync(Limit);

        Assert.Equal(2, tab.History.Count);
        Assert.Contains("\"tile\": \"torso\"", tab.History[0].Run.Job);
        Assert.Contains("\"tile\": \"face\"", tab.History[1].Run.Job);
        Assert.All(tab.History, h => Assert.Equal("Hana", h.Run.SubjectLabel));
        Assert.True(File.Exists(fixture.Paths.HistoryFile));

        // Another look: none of Hana's runs. The other tabs: none of Cleanup's.
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        Assert.Empty(tab.History);
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        Assert.Equal(2, tab.History.Count);
        fixture.Studio.SelectedTab = fixture.Studio.Brows;
        Assert.Empty(fixture.Studio.Brows.History);

        // A new start: the history file is read again.
        var reloaded = new StudioHistory(fixture.Paths.HistoryFile);
        reloaded.Load();
        var runs = reloaded.For(tab.History[0].Run.Subject);
        Assert.Equal(tab.History.Select(h => h.Run.Id), runs.Select(r => r.Id));
        Assert.Equal(tab.History[0].Run.Job, runs[0].Job);
        Assert.Equal(StudioRunResults.Done, runs[0].Result);
        Assert.Equal(3, runs[0].Outputs.Count);
    }

    [Fact]
    public async Task Re_run_runs_the_same_job_again()
    {
        var (_, _, tab) = WithFake(this, "finish");
        await tab.RunAsync().WaitAsync(Limit);
        var first = tab.History[0];
        tab.SelectTile("torso"); // the tab now builds another job; Re-run still runs the recorded one

        await tab.RerunAsync(first).WaitAsync(Limit);

        Assert.Equal(2, tab.History.Count);
        Assert.Equal(first.Run.Job, tab.History[0].Run.Job);
        Assert.Equal(first.Run.Outputs, tab.History[0].Run.Outputs);
        Assert.Equal(StudioRunResults.Done, tab.History[0].Run.Result);
    }

    [Fact]
    public async Task The_pickers_and_options_are_locked_while_a_job_runs()
    {
        var (fixture, fake, tab) = WithFake(this, "gate");
        Assert.True(fixture.Studio.IsIdle);

        var running = tab.RunAsync();
        Assert.True(fake.Wrote.Wait(TimeSpan.FromSeconds(30)));
        Assert.False(fixture.Studio.IsIdle);
        Assert.False(tab.CanRunNow);
        fake.Release.Set();
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(fixture.Studio.IsIdle);
        Assert.True(tab.CanRunNow);
    }

    [Fact]
    public async Task A_look_change_during_a_run_leaves_the_new_looks_screen_alone()
    {
        var (fixture, fake, tab) = WithFake(this, "gate");
        var running = tab.RunAsync();
        Assert.True(fake.Wrote.Wait(TimeSpan.FromSeconds(30)));

        // The pickers are locked in the view; a change that gets through anyway (here, from code).
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");
        var sheetBefore = tab.ReviewSheetPath;
        fake.Release.Set();
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Empty(tab.RunOutputs);
        Assert.Equal(sheetBefore, tab.ReviewSheetPath);
        Assert.Contains("This run was for Hana", tab.RunStatus);
        Assert.Empty(tab.History);
        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Hana");
        var item = Assert.Single(tab.History);
        Assert.Equal(StudioRunResults.Done, item.Run.Result);
    }

    [Fact]
    public async Task A_look_change_clears_the_last_runs_results()
    {
        var (fixture, _, tab) = WithFake(this, "finish");
        await tab.RunAsync().WaitAsync(Limit);
        Assert.NotEmpty(tab.RunOutputs);

        fixture.Studio.Looks.Selected = fixture.Studio.Looks.Items.Single(i => i.Label == "Tan");

        Assert.Empty(tab.RunOutputs);
        Assert.False(tab.HasRunOutputs);
        Assert.Null(tab.RunStatus);
        Assert.False(tab.OpenFolderCommand.CanExecute(null));
    }

    [Fact]
    public void The_history_keeps_the_newest_500_runs()
    {
        var fixture = Fixture();
        var history = new StudioHistory(Path.Combine(fixture.Data, "cap.json"));
        history.Load();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        for (var i = 0; i < StudioHistory.MaxRuns + 5; i++)
            history.Record(new StudioRun { Id = i.ToString(), Subject = "look", Tab = "cleanup", Started = start.AddMinutes(i), Result = StudioRunResults.Done });

        var reloaded = new StudioHistory(history.FilePath);
        reloaded.Load();
        Assert.Equal(500, reloaded.Runs.Count);
        Assert.Equal("5", reloaded.Runs[0].Id);
        Assert.Equal("504", reloaded.For("look")[0].Id);
    }

    [Fact]
    public async Task Version_10_is_newer_than_version_9()
    {
        var (fixture, _, tab) = WithFake(this, "finish", lookVersion: 9);
        await tab.RunAsync().WaitAsync(Limit);
        Assert.Contains("Kestrel.Hana.9.var:/", tab.History[0].Run.Job);

        fixture.UpdateLook(10);

        var item = Assert.Single(tab.History);
        Assert.True(item.HasNewer);
        Assert.Equal("Newer package: Kestrel.Hana.10", item.NewerText);
        Assert.Contains(item.NewerJob!.Inputs, i => i.Contains("Kestrel.Hana.10.var:/", StringComparison.Ordinal));
    }

    [Fact]
    public void Stray_tmp_files_under_the_studio_folder_are_swept_at_start_and_nothing_else()
    {
        var fixture = Fixture();
        var job = Directory.CreateDirectory(Path.Combine(fixture.Paths.StudioFolder, "cleanup", "abcd1234")).FullName;
        File.WriteAllText(Path.Combine(job, "face_blemish_mask_123456.png.tmp"), "half");
        File.WriteAllText(Path.Combine(job, "face_blemish_mask_123456.png"), "kept");
        var elsewhere = Path.Combine(fixture.Paths.Roots.Staging, "looks.tmp");
        File.WriteAllText(elsewhere, "not the studio's");
        var history = fixture.Paths.HistoryFile + ".tmp";
        File.WriteAllText(history, "not the studio folder");

        var studio = new TextureStudioSectionViewModel(() => fixture.Sets, fixture.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null),
            fixture.Paths, work: StudioWork.Inline);

        Assert.False(File.Exists(Path.Combine(job, "face_blemish_mask_123456.png.tmp")));
        Assert.True(File.Exists(Path.Combine(job, "face_blemish_mask_123456.png")));
        Assert.True(File.Exists(elsewhere));
        Assert.True(File.Exists(history));
        Assert.Equal(0, studio.Runs.SweepTempFiles());
    }

    [Fact]
    public async Task Closing_the_app_cancels_the_run_and_waits_for_its_cleanup()
    {
        var (fixture, fake, tab) = WithFake(this, "wait");
        var output = tab.OutputFolder!;
        var running = tab.RunAsync();
        Assert.True(fake.Wrote.Wait(TimeSpan.FromSeconds(30)));

        Assert.True(fixture.Studio.Runs.CancelAndWait(TimeSpan.FromSeconds(10)));

        Assert.False(Directory.Exists(output));
        await running.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(fixture.Studio.Runs.CancelAndWait(TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void A_corrupt_history_file_never_stops_the_studio()
    {
        var fixture = Fixture();
        File.WriteAllText(fixture.Paths.HistoryFile, "{ this is not json");

        var history = new StudioHistory(fixture.Paths.HistoryFile);
        var result = history.Load();

        Assert.Equal(VarManager.Core.Data.DataFileLoadStatus.Unreadable, result.Status);
        Assert.Empty(history.Runs);
        Assert.NotNull(result.PreservedFile);
        Assert.True(File.Exists(result.PreservedFile));
    }

    [Fact]
    public async Task A_run_after_a_corrupt_history_file_is_recorded_in_a_new_one()
    {
        var fake = new FakeJob(CleanupTabViewModel.CleanJobType);
        var data = new StudioFixture(registry: new JobRegistry().Register(fake));
        _fixtures.Add(data);
        File.WriteAllText(data.Paths.HistoryFile, "[1, 2,");
        // A new studio over the same data folder: the first load meets the corrupt file.
        var studio = new TextureStudioSectionViewModel(() => data.Sets, data.User, (_, _) => Task.FromResult<System.Windows.Media.ImageSource?>(null),
            data.Paths, work: StudioWork.Inline, registry: new JobRegistry().Register(fake));
        studio.SetDazScan(data.Daz);
        await studio.ReloadAsync().WaitAsync(Limit);
        studio.Looks.Selected = studio.Looks.Items.Single(i => i.Label == "Hana");
        studio.SelectedTab = studio.Cleanup;

        Assert.Empty(studio.Cleanup.History);
        await studio.Cleanup.RunAsync().WaitAsync(Limit);

        Assert.Single(studio.Cleanup.History);
        var reloaded = new StudioHistory(data.Paths.HistoryFile);
        Assert.Equal(VarManager.Core.Data.DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Single(reloaded.Runs);
        Assert.Single(Directory.GetFiles(data.Data, "studiohistory.json.corrupt-*"));
    }

    [Fact]
    public async Task A_newer_package_version_is_marked_and_re_run_with_it()
    {
        var (fixture, _, tab) = WithFake(this, "finish");
        await tab.RunAsync().WaitAsync(Limit);
        Assert.False(tab.History[0].HasNewer);

        fixture.UpdateLook(2);

        var item = tab.History.Single();
        Assert.True(item.HasNewer);
        Assert.Equal("Newer package: Kestrel.Hana.2", item.NewerText);
        Assert.Contains(item.NewerJob!.Inputs, i => i.Contains("Kestrel.Hana.2.var:/", StringComparison.Ordinal));
        Assert.DoesNotContain(item.NewerJob.Inputs, i => i.Contains("Kestrel.Hana.1.var", StringComparison.Ordinal));

        await tab.RerunAsync(item, newer: true).WaitAsync(Limit);

        Assert.Equal(2, tab.History.Count);
        var rerun = tab.History[0];
        Assert.Equal(StudioRunResults.Done, rerun.Run.Result);
        Assert.Contains("Kestrel.Hana.2.var:/", rerun.Run.Job);
        Assert.NotEqual(item.Run.OutputFolder, rerun.Run.OutputFolder);
        Assert.StartsWith(Path.Combine(fixture.Paths.StudioFolder, "cleanup"), rerun.Run.OutputFolder, StringComparison.OrdinalIgnoreCase);
        Assert.False(rerun.HasNewer);
        // After the update, the tab itself builds the same job as the re-run.
        Assert.Equal(tab.OutputFolder, rerun.Run.OutputFolder);
    }
}

/// <summary>
/// Texture rule 5 for T9-4: Run on the screen writes the same bytes as <c>vmtex run</c> on the saved
/// job. The real converter on the synthetic DAZ library at the smallest tile size the tab offers
/// (2048), so the class runs in the large images collection.
/// </summary>
[Collection(LargeImages.Name)]
public sealed class TextureStudioRunBytesTests : IClassFixture<ReleaseAfterClass<TextureStudioRunBytesTests>>, IDisposable
{
    private readonly StudioFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task Run_writes_the_same_bytes_as_vmtex_run_on_the_saved_job()
    {
        var tab = TextureStudioJobTests.Arrange(_fixture, "convert", "v4");
        await tab.RunAsync().WaitAsync(TextureStudioRunTests.Limit);
        Assert.StartsWith("Done", tab.RunStatus);
        var screen = tab.RunOutputs.ToDictionary(o => o.Name, o => File.ReadAllBytes(o.Path));
        Assert.Contains(screen.Keys, n => n.StartsWith("V4 Skin_torso_D_", StringComparison.Ordinal));

        tab.SaveJobCommand.Execute(null);
        // The preview (T9-3) reads the run's tiles in the background; let it finish before the folder goes.
        await tab.Preview.Pending.WaitAsync(TextureStudioRunTests.Limit);
        Directory.Delete(tab.OutputFolder!, recursive: true);
        var vmtex = JobRunner.RunFile(tab.SavedJobPath!);

        Assert.All(vmtex.Files, f => Assert.True(f.Written));
        Assert.Equal(screen.Keys.Order(), vmtex.Files.Select(f => Path.GetFileName(f.Path)).Order());
        foreach (var file in vmtex.Files)
            Assert.Equal(screen[Path.GetFileName(file.Path)], File.ReadAllBytes(file.Path));
    }
}
