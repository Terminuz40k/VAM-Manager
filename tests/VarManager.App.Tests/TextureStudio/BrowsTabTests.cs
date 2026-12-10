using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Brows;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-7: the Brows tab as numbered steps in plain words, over the face maps only. The look list on
/// Brows shows only looks with a face diffuse, by their face maps; the jobs are the ones the tab built
/// before for the same choices; Find runs the hair flow job after it; the result shows the outline or
/// the hair flow, and the preview zooms on the brows.
/// </summary>
public class BrowsTabTests : IDisposable
{
    private readonly List<StudioFixture> _fixtures = [];

    public void Dispose()
    {
        foreach (var fixture in _fixtures)
            fixture.Dispose();
    }

    private StudioFixture Fixture(JobRegistry? registry = null)
    {
        var fixture = new StudioFixture(registry: registry);
        _fixtures.Add(fixture);
        return fixture;
    }

    [Fact]
    public void On_Brows_the_look_list_shows_only_looks_with_a_face_diffuse_by_their_face_maps()
    {
        var studio = Fixture().Studio;
        // The fixture's looks: Hana (every face map and the body diffuse maps) and Tan (body maps only).
        Assert.Equal(["Hana", "Tan"], studio.Looks.Items.Select(i => i.Label).OrderBy(l => l));
        var hana = studio.Looks.Items.Single(i => i.Label == "Hana");
        Assert.Equal("face, torso, limbs, genitals", hana.ZonesText);

        studio.SelectedTab = studio.Brows;

        Assert.Equal(["Hana"], studio.Looks.Items.Select(i => i.Label));
        Assert.Equal("face: diffuse, specular, gloss, normal", hana.ZonesText);
        Assert.Equal($"{StudioFixture.Size} px", hana.ResolutionText);
        Assert.Equal(1, studio.Looks.HiddenCount);
        Assert.True(studio.Brows.HasLookListNote);
        Assert.Contains("1 other is hidden", studio.Brows.LookListNote);
        Assert.DoesNotContain("torso", hana.ZonesText);
        // The look maps card shows the face row only.
        Assert.Equal(["face"], studio.Brows.LookMaps!.ShownRows.Select(r => r.Zone));

        // Every other tab keeps today's list.
        foreach (var tab in new StudioTabViewModel[] { studio.BodySwap, studio.Cleanup })
        {
            studio.SelectedTab = tab;
            Assert.Equal(["Hana", "Tan"], studio.Looks.Items.Select(i => i.Label).OrderBy(l => l));
            Assert.Equal("face, torso, limbs, genitals", hana.ZonesText);
            Assert.Equal(0, studio.Looks.HiddenCount);
            Assert.Equal(4, tab.LookMaps!.ShownRows.Count);
        }
    }

    [Fact]
    public async Task A_look_without_a_face_diffuse_stays_picked_and_marked_when_moving_to_Brows()
    {
        var studio = Fixture().Studio;
        var tan = studio.Looks.Items.Single(i => i.Label == "Tan");
        studio.Looks.Selected = tan;

        studio.SelectedTab = studio.Brows;

        Assert.Same(tan, studio.Looks.Selected);
        Assert.Contains(tan, studio.Looks.Items);
        Assert.False(tan.FitsScope);
        Assert.Equal("no face maps", tan.ZonesText);
        // Listed (it is the pick), so not counted as hidden.
        Assert.Equal(0, studio.Looks.HiddenCount);
        Assert.False(studio.Brows.HasLookListNote);
        Assert.Contains("no face diffuse", studio.Brows.ProblemsText);

        // A reload (a refresh of the library) keeps it too.
        await studio.ReloadAsync();
        Assert.Equal("Tan", studio.Looks.Selected?.Label);

        studio.SelectedTab = studio.BodySwap;
        Assert.Equal("Tan", studio.Looks.Selected?.Label);
    }

    [Fact]
    public void The_steps_read_in_plain_words_without_tool_names()
    {
        var brows = Fixture().Studio.Brows;

        Assert.Equal(["Find the brows", "Remove the brows", "Remove and regrow"], brows.Operations.Select(o => o.Label));
        Assert.Same(brows.Operations[0], brows.FindChoice);
        Assert.Equal([BrowsTabViewModel.Remove, BrowsTabViewModel.Generate], brows.ActionChoices.Select(c => c.Id));
        Assert.True(brows.IsFindStep);
        Assert.Equal("Run: find the brows", brows.RunLabel);
        var main = new[] { brows.Description, BrowsTabViewModel.FindStepText, BrowsTabViewModel.ChooseStepText, BrowsTabViewModel.RunStepText, brows.ResultText }
            .Concat(brows.Operations.Select(o => o.Label));
        foreach (var text in main)
        {
            Assert.DoesNotContain("brow-", text);
            Assert.DoesNotContain("flow", text.Replace("hair flow", ""), StringComparison.OrdinalIgnoreCase);
            // One plain sentence each.
            Assert.True(text.Count(c => c == '.') <= 2, text);
        }
        // The tool names stay in the tooltips.
        Assert.Contains("brow-detect", brows.FindChoice.ToolTip);
        Assert.All(brows.ActionChoices, c => Assert.Contains("brow-remove", c.ToolTip));

        brows.SelectOperation(BrowsTabViewModel.Generate);
        Assert.False(brows.IsFindStep);
        Assert.Equal("Run: remove and regrow", brows.RunLabel);
        Assert.False(brows.FindChoice.IsSelected);
    }

    /// <summary>The job.json for each choice, field by field, as the tab wrote it before T9-7.</summary>
    [Theory]
    [InlineData(BrowsTabViewModel.Detect, "brow-detect", null)]
    [InlineData(BrowsTabViewModel.Remove, "brow-remove", BrowRemoveJob.RemoveOnly)]
    [InlineData(BrowsTabViewModel.Generate, "brow-remove", BrowRemoveJob.Generate)]
    public void For_the_same_choices_the_tab_writes_the_same_job_as_before(string operation, string type, string? mode)
    {
        var fixture = Fixture();
        var brows = (BrowsTabViewModel)TextureStudioJobTests.Arrange(fixture, "brows", operation);
        var job = JobFile.Parse(brows.JobJson);
        var g2f = StudioDaz.G2f(fixture.Daz);
        var look = fixture.Studio.Look!;
        string Input(string map) => look.Maps.Single(m => m.Zone == "face" && m.Map == map).Input!;

        var expected = new JobFile
        {
            Type = type,
            Inputs = mode is null ? [g2f.Figure!, g2f.UvSet!, Input("diffuse")] : [g2f.Figure!, g2f.UvSet!, Input("diffuse"), Input("normal")],
            Parameters = mode is null
                ? new JsonObject { ["cache"] = fixture.Paths.CacheFolder }
                : new JsonObject { ["cache"] = fixture.Paths.CacheFolder, ["roles"] = "diffuse,normal", ["mode"] = mode },
            Seed = 0,
        };
        expected.Output = Path.Combine(fixture.Paths.StudioFolder, "brows", Hash(expected));

        Assert.Equal(expected.ToJson(), job.ToJson());
        Assert.Equal(expected.Output, brows.OutputFolder);
    }

    [Fact]
    public void An_old_hair_flow_job_still_loads_and_is_the_job_Find_runs_after_it()
    {
        var fixture = Fixture();
        var brows = (BrowsTabViewModel)TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Detect);
        var detect = JobFile.Parse(brows.JobJson);

        var flow = brows.Companion(detect, BrowFlowJob.TypeName);

        // The hair flow job the tab built when Hair flow was a choice: the detect job's inputs and cache.
        var old = new JobFile { Type = BrowFlowJob.TypeName, Inputs = [.. detect.Inputs], Parameters = new JsonObject { ["cache"] = fixture.Paths.CacheFolder }, Seed = 0 };
        old.Output = Path.Combine(fixture.Paths.StudioFolder, "brows", Hash(old));
        Assert.Equal(old.ToJson(), flow.ToJson());
        var loaded = JobFile.Parse(old.ToJson());
        Assert.Equal(BrowFlowJob.TypeName, JobRunner.Check(loaded, fixture.Data).Type);

        // From a remove job the companions are the same jobs.
        brows.SelectOperation(BrowsTabViewModel.Remove);
        var remove = JobFile.Parse(brows.JobJson);
        Assert.Equal(flow.ToJson(), brows.Companion(remove, BrowFlowJob.TypeName).ToJson());
        Assert.Equal(detect.ToJson(), brows.Companion(remove, BrowDetectJob.TypeName).ToJson());
    }

    /// <summary>Stands in for brow-detect and brow-flow: writes the sheet (a real PNG) and, for detect, a brow record.</summary>
    private sealed class FakeBrowJob(string type) : IJobHandler
    {
        public string Type => type;

        public List<string> Ran { get; } = [];

        /// <summary>"finish" (default), "fail" (throws), or "cancel" (runs <see cref="OnFinish"/>, the test's Cancel press, as it ends).</summary>
        public string Then { get; set; } = "finish";

        public Action? OnFinish { get; set; }

        public void Run(JobContext context)
        {
            Ran.Add(type);
            if (Then == "fail")
                throw new JobException($"{type}: the face diffuse is damaged");
            var sheet = new PlanarImage(8, 8, 3);
            if (type == BrowDetectJob.TypeName)
            {
                context.Output.Write("face_brow_overlay", ".png", ImageIO.EncodePng(sheet));
                // Two brows across the upper middle of a 256 px tile.
                var record = """
                    { "resolution": 256, "brows": [
                      { "side": "L", "found": true, "samples": [ { "x": 140, "y": 90 }, { "x": 200, "y": 80 } ] },
                      { "side": "R", "found": true, "samples": [ { "x": 56, "y": 80 }, { "x": 116, "y": 90 } ] } ] }
                    """;
                context.Output.Write("face_brow", ".json", Encoding.UTF8.GetBytes(record));
            }
            else if (type == BrowFlowJob.TypeName)
            {
                sheet[0][0] = 1;
                context.Output.Write("face_brow_flow_overlay", ".png", ImageIO.EncodePng(sheet));
            }
            if (Then == "cancel")
                OnFinish?.Invoke();
        }
    }

    private (FakeBrowJob Detect, FakeBrowJob Flow, BrowsTabViewModel Brows) WithFakes()
    {
        var detect = new FakeBrowJob(BrowDetectJob.TypeName);
        var flow = new FakeBrowJob(BrowFlowJob.TypeName);
        var fixture = Fixture(new JobRegistry().Register(detect).Register(flow).Register(new FakeBrowJob(BrowRemoveJob.TypeName)));
        var brows = (BrowsTabViewModel)TextureStudioJobTests.Arrange(fixture, "brows", BrowsTabViewModel.Detect);
        return (detect, flow, brows);
    }

    [Theory]
    [InlineData("fail")]
    [InlineData("cancel")]
    public async Task A_failed_or_cancelled_Find_does_not_start_the_hair_flow(string then)
    {
        var (detect, flow, brows) = WithFakes();
        detect.Then = then;
        // Cancel pressed just as the detect job ends: what it wrote may stay, but nothing more starts.
        detect.OnFinish = () => brows.CancelCommand.Execute(null);

        await brows.RunAsync().WaitAsync(TextureStudioRunTests.Limit);

        Assert.Single(detect.Ran);
        Assert.Empty(flow.Ran);
        Assert.Equal([BrowDetectJob.TypeName], brows.History.Select(h => h.Run.JobType));
        Assert.False(brows.IsRunning);
        if (then == "fail")
        {
            Assert.True(brows.RunFailed);
            Assert.StartsWith("Failed:", brows.RunStatus);
        }
    }

    [Fact]
    public async Task A_failed_hair_flow_keeps_the_brows_outline_and_says_what_failed()
    {
        var (detect, flow, brows) = WithFakes();
        flow.Then = "fail";
        var folder = brows.OutputFolder;

        await brows.RunAsync().WaitAsync(TextureStudioRunTests.Limit);
        await brows.ResultPending.WaitAsync(TextureStudioRunTests.Limit);

        Assert.Single(flow.Ran);
        Assert.False(brows.RunFailed);
        Assert.StartsWith("Brows found; hair flow failed:", brows.RunStatus);
        Assert.NotNull(brows.OutlinePath);
        Assert.Null(brows.FlowPath);
        Assert.True(brows.HasResultImage);
        Assert.Contains(brows.RunOutputs, o => o.Name.StartsWith("face_brow_overlay_", StringComparison.Ordinal));
        Assert.Equal([StudioRunResults.Failed, StudioRunResults.Done], brows.History.Select(h => h.Run.Result));
        // Open folder opens Find's folder, not the hair flow's.
        Assert.True(brows.OpenFolderCommand.CanExecute(null));
        Assert.Equal(folder, brows.OutputFolder);
    }

    [Fact]
    public async Task Find_runs_the_hair_flow_after_it_and_the_result_shows_either_and_zooms_on_the_brows()
    {
        var (detect, flow, brows) = WithFakes();
        Assert.False(brows.HasResultImage);
        Assert.Contains("step 1", brows.ResultText);

        await brows.RunAsync().WaitAsync(TextureStudioRunTests.Limit);
        await brows.ResultPending.WaitAsync(TextureStudioRunTests.Limit);

        Assert.Single(detect.Ran);
        Assert.Single(flow.Ran);
        Assert.Equal("Brows found; hair flow: done.", brows.RunStatus);
        Assert.False(brows.RunFailed);
        Assert.Equal(2, brows.History.Count);
        Assert.Equal([BrowFlowJob.TypeName, BrowDetectJob.TypeName], brows.History.Select(h => h.Run.JobType));
        Assert.Contains(brows.RunOutputs, o => o.Name.StartsWith("face_brow_overlay_", StringComparison.Ordinal));
        Assert.Contains(brows.RunOutputs, o => o.Name.StartsWith("face_brow_flow_overlay_", StringComparison.Ordinal));
        Assert.StartsWith(brows.OutputFolder!, brows.OutlinePath);
        Assert.NotNull(brows.FlowPath);
        Assert.Contains(brows.Companion(brows.Job!, BrowFlowJob.TypeName).Output, brows.FlowPath);
        Assert.True(brows.HasResultImage);

        Assert.Equal(brows.OutlinePath, brows.ResultPath);
        brows.ShowHairFlow = true;
        Assert.True(brows.HasResultImage);
        Assert.Equal(brows.FlowPath, brows.ResultPath);

        // The preview zooms on the brow on the tile's left (x 56 to 116, y 80 to 90), with the margin.
        var region = brows.Preview.Region;
        Assert.Equal(1 / (60 / 256.0 * (1 + 2 * BrowArea.Margin)), brows.Preview.Zoom, 3);
        Assert.InRange(region.X + region.Width / 2, 86 / 256.0 - 0.01, 86 / 256.0 + 0.01);
        Assert.InRange(region.Y + region.Height / 2, 85 / 256.0 - 0.01, 85 / 256.0 + 0.01);

        // Another step keeps the outline and the hair flow of the same face.
        brows.SelectOperation(BrowsTabViewModel.Remove);
        await brows.Pending.WaitAsync(TextureStudioRunTests.Limit);
        await brows.ResultPending.WaitAsync(TextureStudioRunTests.Limit);
        Assert.True(brows.CanBuild, brows.ProblemsText);
        Assert.NotNull(brows.OutlinePath);
        Assert.NotNull(brows.FlowPath);

        // No look (so no brows found): the preview leaves the last look's brows and shows the whole tile.
        var studio = _fixtures[0].Studio;
        studio.Looks.Selected = null;
        await brows.Pending.WaitAsync(TextureStudioRunTests.Limit);
        await brows.ResultPending.WaitAsync(TextureStudioRunTests.Limit);
        Assert.Equal(1, brows.Preview.Zoom);
        Assert.Null(brows.OutlinePath);
    }

    [Fact]
    public void The_brow_area_is_a_square_round_the_left_brow_with_a_margin_inside_the_tile()
    {
        var area = BrowArea.FromRecord("""
            { "resolution": 1000, "brows": [
              { "samples": [ { "x": 550, "y": 400 }, { "x": 750, "y": 440 } ] },
              { "samples": [ { "x": 250, "y": 400 }, { "x": 450, "y": 440 } ] },
              { "found": false } ] }
            """);

        Assert.NotNull(area);
        var a = area!.Value;
        Assert.Equal(a.Width, a.Height, 6);
        Assert.Equal(0.2 * (1 + 2 * BrowArea.Margin), a.Width, 6);
        Assert.Equal(0.35, a.X + a.Width / 2, 6);
        Assert.Equal(0.42, a.Y + a.Height / 2, 6);
        Assert.Null(BrowArea.FromRecord("""{ "resolution": 1000, "brows": [ { "found": false } ] }"""));
        var corner = BrowArea.Around(0.9, 0.0, 1.0, 0.05);
        Assert.True(corner.X + corner.Width <= 1 && corner.Y >= 0);
    }

    private static string Hash(JobFile job) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(job.ToJson())))[..8];
}
